# JamaDownloader 改造设计：词级对齐 + 说话人/头像 + 去 Cloudflare + UI 精修

日期：2026-06-16
状态：待用户评审

## 1. 背景与痛点

现有 .NET 8 WinForms 应用流程：RSS 列表 → 下载 MP3 → 本地 Whisper（仅取时间）→ WebView2
抓 EdHub 网页文稿 → 把两套文本对齐 → 写 ID3 歌词 + 生成卡拉OK HTML。

用户实测的三个痛点（按优先级）：

1. **文本与音频对齐很差**（首要）。
2. **HTML 显示不如原网页美观**（原网页有说话人区分 + 头像）。
3. **反复 Cloudflare 验证很烦**。

## 2. 根因与 spike 验证结论

- 对齐差的根因有两条：①取时方式弱——为凑词级时间把 Whisper 强切成 15 字符段
  （`WithMaxSegmentLength(15)`），段级时间戳本就不准；②跨两套 ASR 文本用"贪心逐词匹配 +
  线性插值"对齐，用词一分叉就漂移。
- **关键发现**：引用的 Whisper.net 1.7.4 自带 `WithTokenTimestamps()`，`SegmentData.Tokens`
  为 `WhisperToken[]`，每个 token 有 `Start`/`End`（厘秒，/100=秒）。能直接拿**词级时间戳**，
  精度远高于 15 字符 hack。该能力一直在包里，旧代码未用。
- **spike 验证（单集 3:36）**：用 `WithTokenTimestamps()` 取词级时间、用 Whisper 自己的文本
  做逐词高亮卡拉OK页 → 用户确认"准，明显提高"。
- **Cloudflare/对齐同源**：二者都因依赖 EdHub 网页文稿。用户确认"原网页没有时间轴"，排除
  "抓 EdHub 自带时间轴"方案。
- **说话人猜名可行性 spike**：`>>` 标记可切轮次；开场白含 "I'm Kate Schweitzer …" /
  "Staff writer [名]"，可正则抽主持/嘉宾名。但 `>>` 偏粗（3:36 对话仅切 5 段），且存在单人
  播报格式 → 需单/双人自适应，名字不保证 100% 准。

## 3. 方案决策（已与用户确认）

- **架构走 A1+：纯本地 Whisper，自包含**。文本即计时源 → 对齐天生完美；**彻底移除 EdHub
  抓取 → Cloudflare 与跨文本对齐难题一并消失**。
- **说话人**：从 Whisper `>>` 切轮次 + 开场白启发式抽人名 + 单/双人自适应。名字尽力而为，
  不保证准。无真人头像 → 用**首字母彩色圆头像**代替。
- **模型**：默认 `small.en`（医学文本明显更好），UI 提供 tiny/base/small/medium 下拉，
  按需下载，赶时间可降档。
- **软件窗口 UI**：保留 WinForms，**内精修**（不重写为 WPF）。

## 4. 目标架构与数据流

```
RssService.FetchEpisodes ─▶ MainForm 列表
                                  │ 用户选集 + 选模型
                                  ▼
RssService.DownloadMp3 ─▶ MP3
                                  ▼
WhisperTranscriber.Transcribe (WithTokenTimestamps)
        └─▶ Word[]{Start,End,Text,TurnBreak}     // 词级，含 >> 换人标记
                                  ▼
SpeakerLabeler.Label(Word[])
        └─▶ Transcript{ Mode(Mono|Dialogue),
                        Speakers[{Name,Initials,ColorIdx}],
                        Turns[{SpeakerIdx, Word[]}] }
                                  ▼
            ├─▶ Mp3Tagger.EmbedMetadata(mp3, ep, plainText)   // ID3 USLT 歌词
            └─▶ OutputBuilder.BuildHtml(ep, mp3Name, Transcript) ─▶ <slug>.html ─▶ 打开
```

## 5. 组件设计

### 5.1 WhisperTranscriber.cs（重写）

- **职责**：解码 MP3→16k 单声道 PCM（沿用现有 NAudio 逻辑）；用 `WithTokenTimestamps()`
  转写；把 token 合并成"词"，输出词级结果。
- **接口**：
  - `record Word(double Start, double End, string Text, bool TurnBreak)`
  - `record Result(string PlainText, IReadOnlyList<Word> Words)`
  - `Task<Result> TranscribeAsync(string mp3Path, string modelName, Action<string> log, CancellationToken ct)`
  - `Task EnsureModelAsync(HttpClient, string modelName, log, IProgress<double>, ct)` —
    泛化为按模型名下载（tiny/base/small/medium 的 `.en` 变体）。
- **词合并规则**：
  - 跳过特殊/标记 token：`[...]`、单独 `]`、`>>`（`>>` 转成"下一词 TurnBreak=true"）。
  - 一个 token 以空格开头且含字母/数字 → 新词；纯标点（`,` `.` `'s`）并入当前词。
  - 词 `Start`=首子词 Start，`End`=末子词 End；单位 token.Start/100。
  - 保证 `End >= Start`；相邻词时间单调（防御性修补）。
- **删除**：`WithMaxSegmentLength(15)` hack、`CuesToJson`（移到 OutputBuilder 或弃用）、
  所有"仅取时间给 EdHub 对齐用"的注释/逻辑。

### 5.2 SpeakerLabeler.cs（新增）

- **职责**：把词流变成带说话人的轮次结构；判断单/双人；抽人名。
- **接口**：
  - `enum Mode { Mono, Dialogue }`
  - `record Speaker(string Name, string Initials, int ColorIdx)`
  - `record Turn(int SpeakerIdx, IReadOnlyList<WhisperTranscriber.Word> Words)`
  - `record Transcript(Mode Mode, IReadOnlyList<Speaker> Speakers, IReadOnlyList<Turn> Turns)`
  - `static Transcript Label(IReadOnlyList<WhisperTranscriber.Word> words)`
- **轮次切分**：按 `TurnBreak` 切。单人模式（无 TurnBreak 或仅 1 轮且无对话线索）按以下
  规则分段，保证可读、不出现一整块大段：先按**停顿间隔**（相邻词 gap > 0.8s）断段；若某段
  仍超过 ~6 句，则在句末标点处再断，直至每段 ≤ 6 句。
- **单/双人判定**：轮次数 ≥ 2 且开场白含第二人称线索（"joined by" / "Thanks, &lt;Name&gt;" /
  "Staff writer"）→ Dialogue；否则 Mono。
- **抽名（启发式，尽力而为）**：
  - 主持：`\b(I'm|I am)\s+(Dr\.?\s+)?([A-Z][a-z]+(?:\s+[A-Z][a-z]+))`
  - 嘉宾：`\b(joined by|Staff writer|reporter|correspondent|here with)\s+(Dr\.?\s+)?([A-Z][a-z]+(?:\s+[A-Z][a-z]+))`
  - 抽不到 → 回退 "Speaker 1" / "Speaker 2"；单人 → "JAMA Medical News"（不显头像/人名前缀）。
  - `Initials` 取名首字母（"Kate Schweitzer"→"KS"）；`ColorIdx` 按说话人序号取调色板。
- **轮次→说话人分配**：Dialogue 下按 TurnBreak 交替（主持起头）；同一说话人连续轮合并显示。

### 5.3 OutputBuilder.cs（重写 HTML）

- **职责**：渲染最终 HTML（含内联 CSS/JS，无外部依赖，可离线打开）。
- **接口**：`static string BuildHtml(Episode ep, string mp3FileName, SpeakerLabeler.Transcript t)`
- **设计规格**（在已验证的 `spike_design.html` 基础上加头像/人名）：
  - 头部：红色 kicker "JAMA Medical News" + 大号衬线标题 + 元信息（时长/词数）。
  - **吸顶播放器** + 下方红色**进度条**。
  - 转录区：每轮一块，**双人**显示 `[首字母圆头像] 人名` 行 + 该说话人专属颜色；**单人**
    不显头像/前缀，仅分段。
  - 词级：当前词黄底高亮、**已读深/未读淡**、当前词滚动居中。
  - 点击任意词跳转该词时间并播放。
  - 明暗主题自适应（`prefers-color-scheme`）、移动端 viewport、阅读宽度 720px。
  - 同步用 `requestAnimationFrame` 驱动（比 timeupdate 更顺滑）。
- **删除**：旧的 speaker-a/b 二分逻辑、`badge`、EdHub 来源说明。来源行改为
  "本地 Whisper 生成 · 点词跳转"。

### 5.4 Mp3Tagger.cs（基本保留）

- 喂入 Whisper 纯文本（`Result.PlainText`，可选带人名前缀的版本）。其余 ID3 字段不变。

### 5.5 MainForm.cs（流程简化 + UI 精修）

- **流程**：删掉 EdHub 抓取/对齐/对齐回退三步；删掉**默认 debug dump**（改为隐藏的可选
  开关，默认关）。
- **新增**：模型选择下拉（tiny/base/small/medium，默认 small.en），传入 Transcribe/EnsureModel。
- **UI 内精修**（保留 WinForms）：
  - 强调色统一（JAMA 红 `#9a1b2f` 作主按钮/进度）。
  - 列表可读性：行高、隔行底色、列宽自适应、选中态清晰。
  - 顶部"保存到/浏览/打开文件夹"与操作区间距、按钮内边距统一。
  - 状态栏 + 进度条文案更明确（下载/转写/生成各阶段）。
  - 可选：列表上方加**标题过滤框**（输入关键词过滤 287 集），低成本高收益。
- **健壮性**：取消可靠、异常信息清晰、输出目录校验、文件名 slug 不变。

### 5.6 csproj / setup.bat / README

- csproj：移除 `Microsoft.Web.WebView2`。Whisper.net 保持 1.7.4（token 时间戳已支持，无需升级）。
- setup.bat：预下载模型改为 `ggml-small.en.bin`；保留按需下载其它档位。
- README：删除 EdHub/Cloudflare/WebView2 段落；改写"转录与对齐""说话人/头像""模型选择"。

## 6. 删除清单

- `JamaDownloader/TranscriptScraper.cs`
- `JamaDownloader/Aligner.cs`
- `JamaDownloader/TranscriptResult.cs`
- csproj 中 WebView2 依赖
- MainForm 中 EdHub 相关步骤与默认 debug dump

## 7. 验收标准

1. **对齐**：随机一集，逐词高亮跟读无明显超前/滞后，全程不累积漂移（spike 已达此标准）。
2. **美观**：HTML 含头像 + 人名 + 说话人分色 + 进度条 + 明暗主题；双人集正确分人，单人集
   干净分段。
3. **去 Cloudflare**：全流程无任何浏览器/验证弹窗；代码无 WebView2 引用。
4. **模型可选**：UI 切换 tiny/base/small/medium 生效，缺失模型按需下载。
5. **健壮**：网络失败/取消/模型缺失/非对话集均有明确处理，不崩溃、不留半成品。
6. **构建**：`dotnet build` 通过，无 WebView2 包。

## 8. 非目标（Out of Scope）

- 真人头像照片（无来源）。
- 真正的声纹说话人分离（diarization）——本期用 `>>` + 启发式近似。
- WPF/WinUI 重写。
- 旧 `jama_dl.py`（保持现状，不动）。
- 100% 准确的人名/轮次（已与用户约定尽力而为）。
