using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace JamaDownloader;

public sealed class MainForm : Form
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromMinutes(2),
        DefaultRequestHeaders = { { "User-Agent", "JamaDownloader/1.0" } }
    };

    private readonly ListView _list = new();
    private readonly Button _refreshBtn = new();
    private readonly Button _downloadBtn = new();
    private readonly Button _openFolderBtn = new();
    private readonly Button _browseBtn = new();
    private readonly TextBox _folderBox = new();
    private readonly TextBox _log = new();
    private readonly ProgressBar _progress = new();
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _statusLabel = new();
    private readonly CheckBox _openWhenDoneCheck = new();

    private List<Episode> _episodes = new();
    private CancellationTokenSource? _cts;

    public MainForm()
    {
        Text = "JAMA Medical News -- Episode Downloader";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new System.Drawing.Size(960, 640);
        Size = new System.Drawing.Size(1100, 740);
        // Larger, more readable UI font (was 9pt — too small)
        Font = new System.Drawing.Font("Segoe UI", 11F);
        ForeColor = System.Drawing.Color.FromArgb(20, 23, 26);
        BackColor = System.Drawing.Color.FromArgb(248, 249, 250);

        BuildLayout();

        Shown += async (_, _) => await LoadEpisodesAsync();
    }

    private void BuildLayout()
    {
        var top = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 70,
            ColumnCount = 4,
            Padding = new Padding(14, 14, 14, 8),
            RowCount = 1,
        };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var folderLbl = new Label
        {
            Text = "Save to:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 8, 8, 0),
            TextAlign = System.Drawing.ContentAlignment.MiddleLeft,
        };
        _folderBox.Dock = DockStyle.Fill;
        _folderBox.Margin = new Padding(0, 4, 8, 4);
        _folderBox.Text = Path.GetDirectoryName(Application.ExecutablePath) ?? Environment.CurrentDirectory;
        var probe = _folderBox.Text;
        if (probe.Contains("\\bin\\Debug") || probe.Contains("\\bin\\Release"))
            _folderBox.Text = Path.GetFullPath(Path.Combine(probe, "..", "..", "..", ".."));

        _browseBtn.Text = "Browse...";
        _browseBtn.AutoSize = true;
        _browseBtn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _browseBtn.Padding = new Padding(10, 4, 10, 4);
        _browseBtn.Margin = new Padding(4, 2, 4, 2);
        _browseBtn.Click += OnBrowseFolder;

        _openFolderBtn.Text = "Open folder";
        _openFolderBtn.AutoSize = true;
        _openFolderBtn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _openFolderBtn.Padding = new Padding(10, 4, 10, 4);
        _openFolderBtn.Margin = new Padding(4, 2, 4, 2);
        _openFolderBtn.Click += (_, _) =>
        {
            if (Directory.Exists(_folderBox.Text)) Process.Start("explorer.exe", _folderBox.Text);
        };

        top.Controls.Add(folderLbl, 0, 0);
        top.Controls.Add(_folderBox, 1, 0);
        top.Controls.Add(_browseBtn, 2, 0);
        top.Controls.Add(_openFolderBtn, 3, 0);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(14, 4, 14, 8),
        };

        _refreshBtn.Text = "Refresh list";
        _refreshBtn.AutoSize = true;
        _refreshBtn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _refreshBtn.Padding = new Padding(12, 6, 12, 6);
        _refreshBtn.Margin = new Padding(0, 4, 8, 4);
        _refreshBtn.Click += async (_, _) => await LoadEpisodesAsync();

        _downloadBtn.Text = "Download selected";
        _downloadBtn.AutoSize = true;
        _downloadBtn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _downloadBtn.Padding = new Padding(12, 6, 12, 6);
        _downloadBtn.Margin = new Padding(0, 4, 16, 4);
        _downloadBtn.Enabled = false;
        _downloadBtn.Font = new System.Drawing.Font("Segoe UI", 11F, System.Drawing.FontStyle.Bold);
        _downloadBtn.Click += async (_, _) => await DownloadSelectedAsync();

        _openWhenDoneCheck.Text = "Open HTML when done";
        _openWhenDoneCheck.Checked = true;
        _openWhenDoneCheck.AutoSize = true;
        _openWhenDoneCheck.Anchor = AnchorStyles.Left;
        _openWhenDoneCheck.Margin = new Padding(0, 10, 0, 0);

        actions.Controls.Add(_refreshBtn);
        actions.Controls.Add(_downloadBtn);
        actions.Controls.Add(_openWhenDoneCheck);

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.MultiSelect = true;
        _list.GridLines = false;
        _list.HideSelection = false;
        _list.Font = new System.Drawing.Font("Segoe UI", 11F);
        _list.BackColor = System.Drawing.Color.White;
        _list.ForeColor = System.Drawing.Color.FromArgb(20, 23, 26);
        _list.Columns.Add("Title", 500);
        _list.Columns.Add("Date", 140);
        _list.Columns.Add("Length", 90);
        _list.Columns.Add("MP3 filename", 260);
        _list.SelectedIndexChanged += (_, _) => _downloadBtn.Enabled = _list.SelectedItems.Count > 0 && _episodes.Count > 0;
        _list.DoubleClick += async (_, _) => { if (_list.SelectedItems.Count > 0) await DownloadSelectedAsync(); };

        var listPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 6, 14, 6) };
        listPanel.Controls.Add(_list);

        // Bottom: progress bar + log
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 210 };
        _progress.Dock = DockStyle.Top;
        _progress.Height = 20;
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Minimum = 0;
        _progress.Maximum = 1000;
        _log.Dock = DockStyle.Fill;
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.Font = new System.Drawing.Font("Consolas", 10.5F);
        _log.BackColor = System.Drawing.Color.FromArgb(252, 252, 253);
        _log.ForeColor = System.Drawing.Color.FromArgb(31, 35, 40);
        _log.BorderStyle = BorderStyle.FixedSingle;
        var logPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 6, 14, 6) };
        logPanel.Controls.Add(_log);
        bottom.Controls.Add(logPanel);
        bottom.Controls.Add(_progress);

        _statusLabel.Text = "Loading episode list …";
        _status.Items.Add(_statusLabel);

        Controls.Add(listPanel);
        Controls.Add(actions);
        Controls.Add(top);
        Controls.Add(bottom);
        Controls.Add(_status);
    }

    private void OnBrowseFolder(object? sender, EventArgs e)
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose output folder",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            InitialDirectory = _folderBox.Text
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            _folderBox.Text = dlg.SelectedPath;
    }

    private void Log(string msg)
    {
        if (InvokeRequired) { BeginInvoke(() => Log(msg)); return; }
        _log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + msg + Environment.NewLine);
    }

    private void SetStatus(string s)
    {
        if (InvokeRequired) { BeginInvoke(() => SetStatus(s)); return; }
        _statusLabel.Text = s;
    }

    private void SetProgress(double frac)
    {
        if (InvokeRequired) { BeginInvoke(() => SetProgress(frac)); return; }
        _progress.Value = Math.Clamp((int)(frac * 1000), 0, 1000);
    }

    private async Task LoadEpisodesAsync()
    {
        _refreshBtn.Enabled = false;
        _downloadBtn.Enabled = false;
        SetStatus("Fetching RSS feed…");
        Log("Fetching JAMA Medical News RSS …");
        _list.Items.Clear();
        try
        {
            _episodes = (await RssService.FetchEpisodesAsync(_http).ConfigureAwait(true)).ToList();
            foreach (var ep in _episodes)
            {
                var dateStr = ep.PubDate?.ToString("yyyy-MM-dd") ?? "";
                var item = new ListViewItem(new[]
                {
                    ep.Title,
                    dateStr,
                    ep.Duration,
                    ep.Mp3Url.Split('?')[0].Split('/').Last()
                });
                _list.Items.Add(item);
            }
            SetStatus($"Loaded {_episodes.Count} episodes.");
            Log($"Loaded {_episodes.Count} episodes.");
            if (_list.Items.Count > 0) _list.Items[0].Selected = true;
        }
        catch (Exception ex)
        {
            SetStatus("Failed to load RSS.");
            Log($"ERROR: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Failed to load RSS",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _refreshBtn.Enabled = true;
            _downloadBtn.Enabled = _list.SelectedItems.Count > 0;
        }
    }

    private async Task DownloadSelectedAsync()
    {
        if (_episodes.Count == 0 || _list.SelectedItems.Count == 0) return;
        if (!Directory.Exists(_folderBox.Text))
        {
            try { Directory.CreateDirectory(_folderBox.Text); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Output folder is invalid: " + ex.Message,
                    "Bad folder", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        var selectedIndices = _list.SelectedIndices.Cast<int>().ToList();
        var picks = selectedIndices.Select(i => _episodes[i]).ToList();
        var outDir = _folderBox.Text;

        _refreshBtn.Enabled = false;
        _downloadBtn.Enabled = false;
        _cts = new CancellationTokenSource();

        try
        {
            foreach (var ep in picks)
            {
                _cts.Token.ThrowIfCancellationRequested();
                Log("════════════════════════════════════════");
                Log($"Episode: {ep.Title}");

                var slug = OutputBuilder.Slugify(ep.Title);
                var mp3Path = Path.Combine(outDir, $"{slug}.mp3");
                var htmlPath = Path.Combine(outDir, $"{slug}.html");

                // 1. download MP3
                if (File.Exists(mp3Path) && new FileInfo(mp3Path).Length > 1_000_000)
                {
                    Log($"MP3 already exists ({new FileInfo(mp3Path).Length / 1024} KB) — skipping download.");
                }
                else
                {
                    SetStatus("Downloading MP3 …");
                    Log("Downloading MP3 …");
                    var prog = new Progress<double>(f => SetProgress(f));
                    await RssService.DownloadMp3Async(_http, ep.Mp3Url, mp3Path, prog, _cts.Token);
                    Log($"Saved MP3 → {Path.GetFileName(mp3Path)} ({new FileInfo(mp3Path).Length / 1024} KB)");
                }
                SetProgress(0);

                // 2. Make sure the Whisper model is on disk (one-time ~142 MB download)
                SetStatus("Checking Whisper model ...");
                var modelProgress = new Progress<double>(f => SetProgress(f));
                await WhisperTranscriber.EnsureModelAsync(_http, Log, modelProgress, _cts.Token);
                SetProgress(0);

                // 3. Whisper -> per-segment timestamps (we ONLY want the times;
                //    we'll use the EdHub text below for the actual transcript)
                SetStatus("Transcribing with Whisper for timing ...");
                Log("Transcribing with Whisper (for timing) ...");
                WhisperTranscriber.Result wr;
                try
                {
                    wr = await WhisperTranscriber.TranscribeAsync(mp3Path, Log, _cts.Token);
                }
                catch (Exception ex)
                {
                    Log($"WARN: Whisper failed: {ex.Message}");
                    wr = new WhisperTranscriber.Result(
                        $"(Whisper transcription failed: {ex.Message})",
                        Array.Empty<WhisperTranscriber.Cue>());
                }
                Log($"Whisper produced {wr.Cues.Count} timed segments.");

                // 4. EdHub -> authoritative text (better model, speaker labels)
                SetStatus("Fetching EdHub authoritative transcript (WebView2) ...");
                Log("Fetching EdHub transcript via WebView2 ...");
                string edhubText;
                try
                {
                    edhubText = await TranscriptScraper.FetchTranscriptAsync(
                        ep.EdHubUrl, Log, _cts.Token);
                }
                catch (Exception ex)
                {
                    Log($"WARN: EdHub fetch failed ({ex.Message}); falling back to Whisper text.");
                    edhubText = wr.Text;
                }
                Log($"EdHub transcript: {edhubText.Length} chars.");

                // 5. Align EdHub sentences to Whisper timestamps
                SetStatus("Aligning EdHub text to Whisper timestamps ...");
                var edhubSentences = Aligner.ParseEdHubText(edhubText);
                List<Aligner.AlignedSentence> aligned;
                if (wr.Cues.Count > 0 && edhubSentences.Count > 0)
                {
                    aligned = Aligner.Align(edhubSentences, wr.Cues);
                    Log($"Aligned {aligned.Count} sentences to Whisper timestamps.");
                }
                else
                {
                    // No alignment possible -- fall back to evenly spacing the sentences
                    aligned = new List<Aligner.AlignedSentence>();
                    double total = wr.Cues.Count > 0 ? wr.Cues[^1].End : edhubSentences.Count * 4.0;
                    for (int i = 0; i < edhubSentences.Count; i++)
                    {
                        double s = total * i / Math.Max(1, edhubSentences.Count);
                        double e = total * (i + 1) / Math.Max(1, edhubSentences.Count);
                        aligned.Add(new Aligner.AlignedSentence(
                            edhubSentences[i].Speaker, edhubSentences[i].Text, s, e));
                    }
                    Log($"No alignment possible -- {aligned.Count} sentences spaced evenly.");
                }

                // 6. embed authoritative text into MP3 (ID3v2 USLT frame)
                SetStatus("Embedding transcript into MP3 (ID3 tags) ...");
                Mp3Tagger.EmbedMetadata(mp3Path, ep, edhubText, Log);

                // 7. build HTML with EdHub text + Whisper-aligned timestamps
                SetStatus("Building HTML ...");
                var html = OutputBuilder.BuildHtml(ep, Path.GetFileName(mp3Path), aligned);
                await File.WriteAllTextAsync(htmlPath, html, _cts.Token);
                Log($"Saved HTML -> {Path.GetFileName(htmlPath)}");

                // Write a debug dump so we can diagnose alignment issues
                // without having to read the rendered HTML.
                try
                {
                    var dump = new System.Text.StringBuilder();
                    dump.AppendLine($"== Debug dump for: {ep.Title} ==");
                    dump.AppendLine($"Whisper segments: {wr.Cues.Count}");
                    dump.AppendLine($"EdHub chars:      {edhubText.Length}");
                    dump.AppendLine($"Aligned sents:    {aligned.Count}");
                    dump.AppendLine();
                    dump.AppendLine("-- First 10 Whisper segments (showing fineness of timestamps) --");
                    for (int i = 0; i < Math.Min(10, wr.Cues.Count); i++)
                        dump.AppendLine($"  [{i}] {wr.Cues[i].Start:0.00}-{wr.Cues[i].End:0.00} \"{wr.Cues[i].Text}\"");
                    dump.AppendLine();
                    dump.AppendLine("-- Last 5 Whisper segments --");
                    for (int i = Math.Max(0, wr.Cues.Count - 5); i < wr.Cues.Count; i++)
                        dump.AppendLine($"  [{i}] {wr.Cues[i].Start:0.00}-{wr.Cues[i].End:0.00} \"{wr.Cues[i].Text}\"");
                    dump.AppendLine();
                    dump.AppendLine("-- All aligned sentences (speaker | start-end | text) --");
                    foreach (var s in aligned)
                        dump.AppendLine($"  {s.Speaker,-12} {s.Start,7:0.00}-{s.End,7:0.00}  {s.Text}");
                    var dumpPath = Path.Combine(outDir, $"{slug}.debug.txt");
                    await File.WriteAllTextAsync(dumpPath, dump.ToString(), _cts.Token);
                    Log($"Wrote debug dump -> {Path.GetFileName(dumpPath)}");
                }
                catch (Exception ex) { Log($"(debug dump failed: {ex.Message})"); }

                if (_openWhenDoneCheck.Checked)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(htmlPath) { UseShellExecute = true });
                    }
                    catch (Exception ex) { Log($"(could not auto-open: {ex.Message})"); }
                }
            }
            SetStatus($"Done — {picks.Count} episode(s).");
            Log($"All done. Output folder: {outDir}");
        }
        catch (OperationCanceledException)
        {
            SetStatus("Cancelled.");
            Log("Cancelled.");
        }
        catch (Exception ex)
        {
            SetStatus("Failed.");
            var trace = ex.StackTrace ?? "";
            var firstFrame = trace.Split('\n').FirstOrDefault(l => l.Contains("JamaDownloader"))?.Trim()
                             ?? trace.Split('\n').FirstOrDefault()?.Trim()
                             ?? "(no stack)";
            Log($"ERROR ({ex.GetType().Name}): {ex.Message}");
            Log($"  at {firstFrame}");
            // Don't block with a dialog -- the work has typically already succeeded
            // by the time we get here. Just log the exception detail.
        }
        finally
        {
            try { _refreshBtn.Enabled = true; } catch { }
            try { _downloadBtn.Enabled = _list?.SelectedItems?.Count > 0; } catch { }
            try { SetProgress(0); } catch { }
        }
    }
}
