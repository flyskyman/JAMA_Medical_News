using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace JamaDownloader;

/// <summary>
/// Hybrid pipeline: pulls the authoritative AMA EdHub auto-transcript (better
/// model + speaker labels + paragraph breaks) via embedded WebView2. The text
/// is later aligned against Whisper's timestamps in <see cref="Aligner"/>.
/// </summary>
public static class TranscriptScraper
{
    public static async Task<string> FetchTranscriptAsync(
        string edhubUrl, Action<string> log, CancellationToken ct)
    {
        var profileDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JamaDownloader", "webview2");
        Directory.CreateDirectory(profileDir);
        bool firstRun = !Directory.Exists(Path.Combine(profileDir, "EBWebView"));

        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ctReg = ct.Register(() => tcs.TrySetCanceled());

        var form = new ScraperForm(edhubUrl, profileDir, log, firstRun, tcs);
        form.Show();
        return await tcs.Task.ConfigureAwait(false);
    }

    private sealed class ScraperForm : Form
    {
        private readonly WebView2 _web = new();
        private readonly string _url;
        private readonly string _profileDir;
        private readonly Action<string> _log;
        private readonly bool _firstRun;
        private readonly TaskCompletionSource<string> _tcs;
        private System.Windows.Forms.Timer? _pollTimer;
        private DateTime _started;
        private int _lastReportedSec;
        private bool _finished;

        public ScraperForm(string url, string profileDir, Action<string> log,
            bool firstRun, TaskCompletionSource<string> tcs)
        {
            _url = url; _profileDir = profileDir; _log = log;
            _firstRun = firstRun; _tcs = tcs;

            Text = firstRun
                ? "First run -- solve the Cloudflare prompt, please"
                : "Fetching EdHub transcript ...";
            ClientSize = new System.Drawing.Size(firstRun ? 1100 : 900, firstRun ? 800 : 600);
            StartPosition = firstRun ? FormStartPosition.CenterScreen : FormStartPosition.Manual;
            if (!firstRun) Location = new System.Drawing.Point(40, 40);
            ShowInTaskbar = true;

            _web.Dock = DockStyle.Fill;
            Controls.Add(_web);

            Shown += async (_, _) => await InitAsync();
            FormClosing += (s, e) =>
            {
                if (!_tcs.Task.IsCompleted)
                    _tcs.TrySetException(new OperationCanceledException("user closed scrape window"));
            };
        }

        private async Task InitAsync()
        {
            try
            {
                if (!_web.IsHandleCreated) _web.CreateControl();
                var env = await CoreWebView2Environment.CreateAsync(null, _profileDir);
                await _web.EnsureCoreWebView2Async(env);
                _web.CoreWebView2.Settings.UserAgent =
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                    "(KHTML, like Gecko) Chrome/147.0.0.0 Safari/537.36 Edg/147.0.0.0";
                _web.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
                _web.CoreWebView2.Navigate(_url);
                _started = DateTime.UtcNow;
                _log($"WebView2 navigating to {_url}");
            }
            catch (Exception ex) { Fail(ex.Message); }
        }

        private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            _log($"Page loaded (httpStatus={e.HttpStatusCode}). Polling for transcript ...");
            _pollTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _pollTimer.Tick += async (_, _) => await PollAsync();
            _pollTimer.Start();
        }

        private async Task PollAsync()
        {
            if (_finished || _pollTimer == null) return;
            try
            {
                var elapsed = (DateTime.UtcNow - _started).TotalSeconds;
                const int timeoutSec = 180;
                if (elapsed > timeoutSec)
                {
                    var rawT = await _web.CoreWebView2.ExecuteScriptAsync("document.title");
                    var ttl = JsonSerializer.Deserialize<string>(rawT) ?? "";
                    Fail($"transcript not retrieved in {(int)elapsed}s (page title='{ttl}'). " +
                         "Cloudflare verification was not completed -- click the checkbox in the open window if shown.");
                    return;
                }

                int sec = (int)elapsed;
                if (sec >= 5 && sec - _lastReportedSec >= 10)
                {
                    var rawT = await _web.CoreWebView2.ExecuteScriptAsync("document.title");
                    var ttl = JsonSerializer.Deserialize<string>(rawT) ?? "";
                    var likelyCf = ttl.Length > 0 && (ttl.Contains("moment", StringComparison.OrdinalIgnoreCase) ||
                                                      ttl.Contains("just a", StringComparison.OrdinalIgnoreCase) ||
                                                      ttl.Contains("稍候") ||
                                                      ttl.Contains("patienter", StringComparison.OrdinalIgnoreCase));
                    _log($"Still polling (t={sec}s, title='{ttl}'){(likelyCf ? " -- please click the Cloudflare checkbox" : "")}");
                    if (likelyCf) { BringToFront(); Activate(); }
                    _lastReportedSec = sec;
                }

                // Strategy: find every block-level element whose text starts
                // with "Speaker:" pattern. Concatenate them in DOM order,
                // skipping exact duplicates. Robust to any DOM nesting.
                const string js = @"
(() => {
  const speakerStart = /^\s*[A-Z][a-zA-Z]+:\s+\S/;
  const candidates = [...document.querySelectorAll('p,li,div,section')];
  const seen = new Set();
  const parts = [];
  for (const el of candidates) {
    const raw = (el.innerText || '').trim();
    if (raw.length < 5 || raw.length > 8000) continue;
    if (!speakerStart.test(raw)) continue;
    // Avoid grabbing a parent that contains multiple speaker turns -- that
    // would duplicate everything its children also emit. So skip if this
    // element wraps a child that ALSO matches.
    let childMatches = false;
    for (const child of el.children) {
      const c = (child.innerText || '').trim();
      if (speakerStart.test(c)) { childMatches = true; break; }
    }
    if (childMatches) continue;
    // Collapse internal whitespace for dedup key
    const key = raw.replace(/\s+/g, ' ');
    if (seen.has(key)) continue;
    seen.add(key);
    parts.push(raw);
  }
  return parts.join('\n\n');
})()";
                var raw = await _web.CoreWebView2.ExecuteScriptAsync(js);
                var text = JsonSerializer.Deserialize<string>(raw) ?? "";
                if (text.Length > 300) { Done(text); return; }
            }
            catch (Exception ex) { if (!_finished) Fail(ex.Message); }
        }

        private void Done(string text)
        {
            if (_finished) return;
            _finished = true;
            try { _pollTimer?.Stop(); _pollTimer?.Dispose(); } catch { }
            _pollTimer = null;
            _log($"EdHub transcript fetched ({text.Length} chars).");
            _tcs.TrySetResult(text);
            if (IsHandleCreated) BeginInvoke(() => { try { Close(); } catch { } });
        }
        private void Fail(string msg)
        {
            if (_finished) return;
            _finished = true;
            try { _pollTimer?.Stop(); _pollTimer?.Dispose(); } catch { }
            _pollTimer = null;
            _log("ERROR: " + msg);
            if (!_tcs.Task.IsCompleted)
                _tcs.TrySetException(new InvalidOperationException(msg));
            if (IsHandleCreated) BeginInvoke(() => { try { Close(); } catch { } });
        }
    }
}
