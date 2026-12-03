#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DeadlockPlayground.Tools;
using HttpClient = System.Net.Http.HttpClient;

public partial class ChangelogModalUI : PanelContainer
{
    [Signal] public delegate void DialogClosedEventHandler();

    public const string CurrentVersion = "v1.0.1";
    public const string ConfigPath = "user://settings.cfg";
    public const string ConfigSection = "News";
    public const string ConfigKey = "LastReadVersion";
    public const string LastSeenAppVersionKey = "LastSeenAppVersion";
    public const string DefaultWebsiteUrl = "https://deadlock-playground.top/";
    public const string DefaultDiscordUrl = "https://discord.gg/tWHuT6ywV";

    private const string ColusFontPath = "res://assets/fonts/Colus-Regular.ttf";
    private const string DahliaFontPath = "res://assets/fonts/dahlia-bold.otf";

    private static readonly Regex StandaloneImageRegex = new(@"^!\[([^\]]*)\]\(([^)\s]+)(?:\s+""[^""]*"")?\)$", RegexOptions.Compiled);
    private static readonly Regex BareUrlRegex = new(@"(?<![=""(\[])(https?://[^\s<>\[\]()]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HttpClient MediaHttpClient = CreateMediaHttpClient();

    public const string InitialChangelogMarkdown = @"### Version 1.0.1 — New Heroes & Topbar Menu

#### New Content:
* Added support for 6 new update heroes from `models/heroes_wip/`:
  - Violet
  - Baba
  - Deadman Danny
  - Nurse Harrow
  - Ratking
  - Solomon
* Highlighted the new WIP roster in the Hero Selection menu with dedicated badges.
* Added update topbar menu and changelog viewing modal.";

    private sealed class ContentBlock
    {
        public bool IsMedia { get; init; }
        public string MarkdownText { get; init; } = "";
        public string MediaUrl { get; init; } = "";
        public string MediaAlt { get; init; } = "";
    }

    private sealed class AnimatedGifSlot
    {
        public TextureRect Target { get; init; } = null!;
        public List<ImageTexture> Frames { get; init; } = new();
        public List<float> Delays { get; init; } = new();
        public int CurrentFrame { get; set; }
        public float Elapsed { get; set; }
    }

    private Button? _btnClose;
    private Button? _btnBottomClose;
    private Button? _btnRefresh;
    private Button? _btnWebsite;
    private Button? _btnDiscord;
    private PanelContainer? _contentCard;
    private ScrollContainer? _scrollContainer;
    private VBoxContainer? _contentList;
    private Label? _titleLabel;
    private Label? _statusBadge;

    private Font? _colusFont;
    private Font? _dahliaFont;

    private string _activeVersion = GetNormalizedLocalVersion();
    private string _websiteUrl = DefaultWebsiteUrl;
    private string _discordUrl = DefaultDiscordUrl;
    private bool _isLoading = false;
    private bool _pendingForceRefresh = false;
    private int _renderGeneration = 0;

    private readonly List<AnimatedGifSlot> _activeGifs = new();

    public string ActiveVersion => _activeVersion;

    private static HttpClient CreateMediaHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.Add("User-Agent", "DeadlockPlayground-Client");
        return client;
    }

    public override void _Ready()
    {
        _colusFont = ResourceLoader.Load<Font>(ColusFontPath);
        _dahliaFont = ResourceLoader.Load<Font>(DahliaFontPath);

        _titleLabel = GetNodeOrNull<Label>("MarginContainer/VBoxContainer/HeaderBar/Title")
                   ?? FindChild("Title", true, false) as Label;
        _statusBadge = GetNodeOrNull<Label>("MarginContainer/VBoxContainer/HeaderBar/StatusBadge")
                    ?? FindChild("StatusBadge", true, false) as Label;
        _btnRefresh = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/HeaderBar/BtnRefresh")
                   ?? FindChild("BtnRefresh", true, false) as Button;
        _btnClose = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/HeaderBar/BtnClose")
                 ?? FindChild("BtnClose", true, false) as Button;
        _btnBottomClose = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/BottomBar/BtnBottomClose")
                       ?? FindChild("BtnBottomClose", true, false) as Button;
        _btnWebsite = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/BottomBar/BtnWebsite")
                   ?? FindChild("BtnWebsite", true, false) as Button;
        _btnDiscord = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/BottomBar/BtnDiscord")
                   ?? FindChild("BtnDiscord", true, false) as Button;
        _contentCard = GetNodeOrNull<PanelContainer>("MarginContainer/VBoxContainer/ContentCard")
                    ?? FindChild("ContentCard", true, false) as PanelContainer;
        _scrollContainer = GetNodeOrNull<ScrollContainer>("MarginContainer/VBoxContainer/ContentCard/Margin/ScrollContainer")
                        ?? FindChild("ScrollContainer", true, false) as ScrollContainer;
        _contentList = GetNodeOrNull<VBoxContainer>("MarginContainer/VBoxContainer/ContentCard/Margin/ScrollContainer/ContentList")
                    ?? FindChild("ContentList", true, false) as VBoxContainer;

        if (_contentList == null && _scrollContainer != null)
        {
            _contentList = new VBoxContainer
            {
                Name = "ContentList",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill
            };
            _contentList.AddThemeConstantOverride("separation", 14);
            _scrollContainer.AddChild(_contentList);
        }

        ApplyVisualTheme();
        ApplyResponsiveSize();

        if (GetViewport() != null)
        {
            GetViewport().SizeChanged += ApplyResponsiveSize;
        }

        if (_btnClose != null) _btnClose.Pressed += Close;
        if (_btnBottomClose != null) _btnBottomClose.Pressed += Close;
        if (_btnRefresh != null) _btnRefresh.Pressed += () => _ = RefreshFeedAsync(true);
        if (_btnWebsite != null) _btnWebsite.Pressed += OnWebsiteClicked;
        if (_btnDiscord != null)
        {
            _btnDiscord.Pressed += OnDiscordClicked;
            _btnDiscord.Text = "Discord";
            _btnDiscord.TooltipText = $"Join the official Deadlock Playground Discord ({_discordUrl})";
        }

        SetChangelogContent(InitialChangelogMarkdown);
        MouseFilter = MouseFilterEnum.Stop;

        // Kick off initial background feed fetch
        _ = RefreshFeedAsync(false);
    }

    public override void _Process(double delta)
    {
        if (!Visible || _activeGifs.Count == 0)
            return;

        float dt = (float)delta;
        for (int i = _activeGifs.Count - 1; i >= 0; i--)
        {
            var slot = _activeGifs[i];
            if (!IsInstanceValid(slot.Target) || slot.Frames.Count <= 1)
            {
                if (!IsInstanceValid(slot.Target))
                    _activeGifs.RemoveAt(i);
                continue;
            }

            slot.Elapsed += dt;
            float frameDelay = slot.Delays[slot.CurrentFrame];
            if (slot.Elapsed >= frameDelay)
            {
                slot.Elapsed -= frameDelay;
                if (slot.Elapsed > frameDelay) slot.Elapsed = 0f;
                slot.CurrentFrame = (slot.CurrentFrame + 1) % slot.Frames.Count;
                slot.Target.Texture = slot.Frames[slot.CurrentFrame];
            }
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        // Consume wheel events that bubble past ScrollContainer (e.g. at top/bottom boundary)
        // without blocking ScrollContainer's own wheel scrolling.
        if (@event is InputEventMouseButton mb &&
            (mb.ButtonIndex == MouseButton.WheelUp || mb.ButtonIndex == MouseButton.WheelDown))
        {
            AcceptEvent();
        }
    }

    private void ApplyResponsiveSize()
    {
        Vector2 vpSize = GetViewportRect().Size;
        if (vpSize.X <= 1f || vpSize.Y <= 1f)
            return;

        float targetW = Mathf.Clamp(vpSize.X * 0.62f, 760f, 1080f);
        float targetH = Mathf.Clamp(vpSize.Y * 0.76f, 560f, 800f);
        targetW = Mathf.Min(targetW, Mathf.Max(520f, vpSize.X - 64f));
        targetH = Mathf.Min(targetH, Mathf.Max(420f, vpSize.Y - 64f));

        CustomMinimumSize = new Vector2(targetW, targetH);
        OffsetLeft = -targetW * 0.5f;
        OffsetRight = targetW * 0.5f;
        OffsetTop = -targetH * 0.5f;
        OffsetBottom = targetH * 0.5f;
    }

    private void ApplyVisualTheme()
    {
        // Modal outer container: deep Deadlock obsidian with antique brass trim
        var modalStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.063f, 0.082f, 0.094f, 0.985f),
            BorderColor = new Color(0.45f, 0.39f, 0.29f, 0.85f),
            ShadowColor = new Color(0f, 0f, 0f, 0.65f),
            ShadowSize = 18
        };
        modalStyle.SetBorderWidthAll(1);
        modalStyle.SetCornerRadiusAll(10);
        AddThemeStyleboxOverride("panel", modalStyle);

        // Inner recessed content card
        if (_contentCard != null)
        {
            var cardStyle = new StyleBoxFlat
            {
                BgColor = new Color(0.043f, 0.058f, 0.068f, 0.96f),
                BorderColor = new Color(0.16f, 0.22f, 0.21f, 0.9f)
            };
            cardStyle.SetBorderWidthAll(1);
            cardStyle.SetCornerRadiusAll(8);
            _contentCard.AddThemeStyleboxOverride("panel", cardStyle);
        }

        // Title uses Colus exclusively
        if (_titleLabel != null)
        {
            if (_colusFont != null) _titleLabel.AddThemeFontOverride("font", _colusFont);
            _titleLabel.AddThemeFontSizeOverride("font_size", 22);
            _titleLabel.AddThemeColorOverride("font_color", new Color("#F2E2C4"));
        }

        // Status badge uses Colus for crisp header parity
        if (_statusBadge != null)
        {
            if (_colusFont != null) _statusBadge.AddThemeFontOverride("font", _colusFont);
            _statusBadge.AddThemeFontSizeOverride("font_size", 13);
        }

        // Buttons use Colus with refined color roles
        StyleButton(_btnRefresh,
            bgNormal: new Color(0.10f, 0.14f, 0.15f, 0.95f),
            bgHover: new Color(0.15f, 0.20f, 0.21f, 1.0f),
            borderColor: new Color(0.28f, 0.36f, 0.34f, 0.9f),
            textColor: new Color("#DCE6E1"),
            fontSize: 13);

        if (_btnClose != null)
        {
            if (_colusFont != null) _btnClose.AddThemeFontOverride("font", _colusFont);
            _btnClose.AddThemeFontSizeOverride("font_size", 16);
            _btnClose.AddThemeColorOverride("font_color", new Color("#A6B5AE"));
            _btnClose.AddThemeColorOverride("font_hover_color", new Color("#F2E2C4"));
        }

        StyleButton(_btnWebsite,
            bgNormal: new Color(0.10f, 0.14f, 0.15f, 0.95f),
            bgHover: new Color(0.16f, 0.21f, 0.22f, 1.0f),
            borderColor: new Color(0.32f, 0.40f, 0.37f, 0.9f),
            textColor: new Color("#E6DEC8"),
            fontSize: 14);

        StyleButton(_btnDiscord,
            bgNormal: new Color(0.22f, 0.26f, 0.56f, 0.92f),
            bgHover: new Color(0.34f, 0.40f, 0.95f, 1.0f),
            borderColor: new Color(0.45f, 0.51f, 0.96f, 0.85f),
            textColor: new Color("#F4F6FF"),
            fontSize: 14);

        StyleButton(_btnBottomClose,
            bgNormal: new Color(0.24f, 0.20f, 0.14f, 0.96f),
            bgHover: new Color(0.34f, 0.28f, 0.19f, 1.0f),
            borderColor: new Color(0.75f, 0.62f, 0.39f, 0.92f),
            textColor: new Color("#F6E9CE"),
            fontSize: 14);
    }

    private void StyleButton(Button? btn, Color bgNormal, Color bgHover, Color borderColor, Color textColor, int fontSize)
    {
        if (btn == null) return;
        if (_colusFont != null) btn.AddThemeFontOverride("font", _colusFont);
        btn.AddThemeFontSizeOverride("font_size", fontSize);
        btn.AddThemeColorOverride("font_color", textColor);
        btn.AddThemeColorOverride("font_hover_color", Colors.White);
        btn.AddThemeColorOverride("font_pressed_color", new Color("#F2E2C4"));

        var normal = new StyleBoxFlat
        {
            BgColor = bgNormal,
            BorderColor = borderColor,
            ContentMarginLeft = 14,
            ContentMarginRight = 14,
            ContentMarginTop = 6,
            ContentMarginBottom = 6
        };
        normal.SetBorderWidthAll(1);
        normal.SetCornerRadiusAll(6);

        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = bgHover;
        hover.BorderColor = borderColor.Lightened(0.2f);

        var pressed = (StyleBoxFlat)normal.Duplicate();
        pressed.BgColor = bgNormal.Darkened(0.2f);

        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", pressed);
        btn.AddThemeStyleboxOverride("focus", hover);
    }

    public async Task RefreshFeedAsync(bool forceRefresh)
    {
        if (_isLoading)
        {
            if (forceRefresh) _pendingForceRefresh = true;
            return;
        }
        _isLoading = true;

        if (_statusBadge != null)
        {
            _statusBadge.Text = "Checking...";
            _statusBadge.AddThemeColorOverride("font_color", new Color("#F0B254"));
        }

        try
        {
            var payload = await ChangelogFeedService.GetChangelogAsync(forceRefresh).ConfigureAwait(true);
            if (payload != null)
            {
                string displayMarkdown = ResolveDisplayMarkdown(payload);
                if (!string.IsNullOrEmpty(displayMarkdown))
                {
                    SetChangelogContent(displayMarkdown);
                }

                if (!string.IsNullOrEmpty(payload.Title) && _titleLabel != null)
                {
                    _titleLabel.Text = payload.Title;
                }

                if (!string.IsNullOrEmpty(payload.LatestVersion))
                {
                    _activeVersion = payload.LatestVersion.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                        ? payload.LatestVersion
                        : $"v{payload.LatestVersion}";
                }

                if (payload.Links.TryGetValue("website", out var webUrl) && !string.IsNullOrEmpty(webUrl))
                {
                    _websiteUrl = webUrl;
                }
                if (payload.Links.TryGetValue("discord", out var discUrl) && !string.IsNullOrEmpty(discUrl))
                {
                    _discordUrl = discUrl.Trim();
                    if (_btnDiscord != null)
                    {
                        _btnDiscord.Text = "Discord";
                        _btnDiscord.TooltipText = $"Join the official Deadlock Playground Discord ({_discordUrl})";
                    }
                }

                if (_statusBadge != null)
                {
                    if (payload.IsFromRemote)
                    {
                        _statusBadge.Text = $"{_activeVersion} • Online";
                        _statusBadge.AddThemeColorOverride("font_color", new Color("#7CC49B"));
                    }
                    else if (payload.IsFromCache)
                    {
                        _statusBadge.Text = $"{_activeVersion} • Cached";
                        _statusBadge.AddThemeColorOverride("font_color", new Color("#A6B5AE"));
                    }
                    else
                    {
                        _statusBadge.Text = $"{_activeVersion} • Offline";
                        _statusBadge.AddThemeColorOverride("font_color", new Color("#8F9E98"));
                    }
                }

                // If modal is visible, mark version read immediately
                if (Visible)
                {
                    MarkVersionAsRead(_activeVersion);
                }

                StudioUIManager.Instance?.UpdateNewsBadgeState();
            }
        }
        catch (Exception ex)
        {
            GD.Print($"[ChangelogModalUI] Error refreshing feed: {ex.Message}");
            if (_statusBadge != null)
            {
                _statusBadge.Text = $"{_activeVersion} • Offline";
                _statusBadge.AddThemeColorOverride("font_color", new Color("#8F9E98"));
            }
        }
        finally
        {
            _isLoading = false;
            if (_pendingForceRefresh)
            {
                _pendingForceRefresh = false;
                _ = RefreshFeedAsync(true);
            }
        }
    }

    /// <summary>
    /// Resolves the markdown body to display from a changelog payload.
    /// If <see cref="ChangelogPayload.Markdown"/> is empty or only contains a single title line
    /// while <see cref="ChangelogPayload.History"/> has structured highlights, synthesizes the full markdown body.
    /// </summary>
    private static string ResolveDisplayMarkdown(ChangelogPayload payload)
    {
        string rawMd = payload.Markdown?.Trim() ?? "";
        var latestEntry = payload.History is { Count: > 0 } ? payload.History[0] : null;
        bool hasHighlights = latestEntry?.Highlights is { Count: > 0 };

        if (!string.IsNullOrEmpty(rawMd))
        {
            string[] nonEmptyLines = rawMd.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (nonEmptyLines.Length > 1 || !hasHighlights)
            {
                return rawMd;
            }
        }

        if (hasHighlights && latestEntry != null)
        {
            var sb = new StringBuilder();
            string header = !string.IsNullOrEmpty(latestEntry.Title)
                ? latestEntry.Title
                : (!string.IsNullOrEmpty(payload.Title) ? payload.Title : $"Version {payload.LatestVersion}");
            sb.AppendLine($"### {header}");
            sb.AppendLine();

            foreach (string rawLine in latestEntry.Highlights)
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;
                string trimmed = rawLine.Trim();
                trimmed = Regex.Replace(trimmed, @"^(#{1,6})(?=[^\s#])", "$1 ");

                if (trimmed.StartsWith("#", StringComparison.Ordinal) ||
                    StandaloneImageRegex.IsMatch(trimmed) ||
                    Regex.IsMatch(trimmed, @"^(?:-{3,}|={3,}|\*{3,}|_{3,})$") ||
                    trimmed.StartsWith(">", StringComparison.Ordinal) ||
                    trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    sb.AppendLine();
                    sb.AppendLine(trimmed);
                }
                else if (Regex.IsMatch(rawLine, @"^\s*[-*+•]\s+"))
                {
                    sb.AppendLine(rawLine.TrimEnd());
                }
                else
                {
                    sb.AppendLine($"* {trimmed}");
                }
            }

            return sb.ToString().Trim();
        }

        return rawMd;
    }

    public void SetChangelogContent(string markdown)
    {
        if (_contentList == null)
            return;

        _renderGeneration++;
        int myGen = _renderGeneration;
        _activeGifs.Clear();

        foreach (Node child in _contentList.GetChildren())
        {
            child.QueueFree();
        }

        var blocks = ParseMarkdownIntoBlocks(markdown);
        foreach (var block in blocks)
        {
            if (!block.IsMedia)
            {
                string bbcode = ConvertMarkdownToBbcode(block.MarkdownText);
                if (string.IsNullOrWhiteSpace(bbcode))
                    continue;

                var rtl = CreateStyledRichTextLabel();
                rtl.Text = bbcode;
                _contentList.AddChild(rtl);
            }
            else
            {
                var mediaCard = CreateMediaCard(block.MediaAlt, block.MediaUrl, myGen);
                _contentList.AddChild(mediaCard);
            }
        }

        if (_scrollContainer != null)
        {
            _scrollContainer.ScrollVertical = 0;
        }
    }

    private RichTextLabel CreateStyledRichTextLabel()
    {
        var rtl = new RichTextLabel
        {
            BbcodeEnabled = true,
            FitContent = true,
            ScrollActive = false,
            SelectionEnabled = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass
        };

        // Dahlia for all body text (normal/bold/italic/mono) so fonts never clash mid-sentence;
        // Headers explicitly switch to Colus via [font=res://assets/fonts/Colus-Regular.ttf].
        if (_dahliaFont != null)
        {
            rtl.AddThemeFontOverride("normal_font", _dahliaFont);
            rtl.AddThemeFontOverride("bold_font", _dahliaFont);
            rtl.AddThemeFontOverride("italics_font", _dahliaFont);
            rtl.AddThemeFontOverride("bold_italics_font", _dahliaFont);
            rtl.AddThemeFontOverride("mono_font", _dahliaFont);
        }

        rtl.AddThemeFontSizeOverride("normal_font_size", 20);
        rtl.AddThemeFontSizeOverride("bold_font_size", 20);
        rtl.AddThemeFontSizeOverride("italics_font_size", 20);
        rtl.AddThemeFontSizeOverride("bold_italics_font_size", 20);
        rtl.AddThemeFontSizeOverride("mono_font_size", 19);
        rtl.AddThemeColorOverride("default_color", new Color("#E6DEC8"));
        rtl.AddThemeConstantOverride("line_separation", 7);

        rtl.MetaClicked += OnMetaClicked;
        rtl.MetaHoverStarted += OnMetaHoverStarted;
        rtl.MetaHoverEnded += OnMetaHoverEnded;
        return rtl;
    }

    private PanelContainer CreateMediaCard(string alt, string rawUrl, int generation)
    {
        string resolvedUrl = ResolveMediaUrl(rawUrl);

        var card = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass
        };
        var cardStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.068f, 0.088f, 0.102f, 0.95f),
            BorderColor = new Color(0.22f, 0.29f, 0.28f, 0.85f),
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 10,
            ContentMarginBottom = 10
        };
        cardStyle.SetBorderWidthAll(1);
        cardStyle.SetCornerRadiusAll(8);
        card.AddThemeStyleboxOverride("panel", cardStyle);

        var vbox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass
        };
        vbox.AddThemeConstantOverride("separation", 6);
        card.AddChild(vbox);

        bool isGifUrl = resolvedUrl.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);

        var statusLabel = new Label
        {
            Text = isGifUrl ? "Loading animated GIF..." : "Loading image...",
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore
        };
        if (_dahliaFont != null) statusLabel.AddThemeFontOverride("font", _dahliaFont);
        statusLabel.AddThemeFontSizeOverride("font_size", 17);
        statusLabel.AddThemeColorOverride("font_color", new Color("#8FA39B"));
        vbox.AddChild(statusLabel);

        var texRect = new TextureRect
        {
            Visible = false,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Pass,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = resolvedUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? $"Click to open in browser: {resolvedUrl}"
                : alt
        };
        texRect.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left &&
                resolvedUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                OS.ShellOpen(resolvedUrl);
            }
        };
        vbox.AddChild(texRect);

        if (IsMeaningfulAltText(alt))
        {
            var caption = new Label
            {
                Text = alt.Trim(),
                HorizontalAlignment = HorizontalAlignment.Center,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                MouseFilter = MouseFilterEnum.Ignore
            };
            if (_dahliaFont != null) caption.AddThemeFontOverride("font", _dahliaFont);
            caption.AddThemeFontSizeOverride("font_size", 16);
            caption.AddThemeColorOverride("font_color", new Color("#9FB1AA"));
            vbox.AddChild(caption);
        }

        _ = LoadMediaIntoCardAsync(rawUrl, resolvedUrl, texRect, statusLabel, generation);
        return card;
    }

    private static bool IsMeaningfulAltText(string alt)
    {
        if (string.IsNullOrWhiteSpace(alt)) return false;
        string t = alt.Trim().ToLowerInvariant();
        if (t == "alt text" || t == "image" || t == "img" || t == "gif" ||
            Regex.IsMatch(t, @"^(gif|img|image)\s*\d+$"))
            return false;
        return true;
    }

    private string ResolveMediaUrl(string rawUrl)
    {
        string trimmed = rawUrl.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        if (trimmed.StartsWith("/", StringComparison.Ordinal))
        {
            string baseUrl = _websiteUrl.TrimEnd('/');
            return $"{baseUrl}{trimmed}";
        }

        return trimmed;
    }

    private async Task LoadMediaIntoCardAsync(
        string rawUrl,
        string resolvedUrl,
        TextureRect texRect,
        Label statusLabel,
        int generation)
    {
        try
        {
            byte[]? bytes = await FetchMediaBytesAsync(rawUrl, resolvedUrl).ConfigureAwait(false);
            if (bytes == null || bytes.Length == 0)
            {
                Callable.From(() =>
                {
                    if (generation != _renderGeneration || !IsInstanceValid(statusLabel)) return;
                    statusLabel.Text = $"Media unavailable ({Path.GetFileName(rawUrl)})";
                    statusLabel.AddThemeColorOverride("font_color", new Color("#B88B73"));
                }).CallDeferred();
                return;
            }

            if (GifDecoder.IsGifHeader(bytes))
            {
                var decodedGif = await Task.Run(() => GifDecoder.Decode(bytes)).ConfigureAwait(false);
                if (decodedGif == null || decodedGif.Frames.Count == 0)
                {
                    Callable.From(() =>
                    {
                        if (generation != _renderGeneration || !IsInstanceValid(statusLabel)) return;
                        statusLabel.Text = "Could not decode animated GIF.";
                    }).CallDeferred();
                    return;
                }

                Callable.From(() =>
                {
                    if (generation != _renderGeneration || !IsInstanceValid(texRect) || !IsInstanceValid(statusLabel))
                        return;

                    var textures = new List<ImageTexture>(decodedGif.Frames.Count);
                    var delays = new List<float>(decodedGif.Frames.Count);
                    foreach (var frame in decodedGif.Frames)
                    {
                        var img = Image.CreateFromData(decodedGif.Width, decodedGif.Height, false, Image.Format.Rgba8, frame.RgbaPixels);
                        textures.Add(ImageTexture.CreateFromImage(img));
                        delays.Add(frame.DelaySeconds);
                    }

                    ApplySizedTexture(texRect, textures[0], decodedGif.Width, decodedGif.Height);
                    statusLabel.Visible = false;

                    if (textures.Count > 1)
                    {
                        _activeGifs.Add(new AnimatedGifSlot
                        {
                            Target = texRect,
                            Frames = textures,
                            Delays = delays,
                            CurrentFrame = 0,
                            Elapsed = 0f
                        });
                    }
                }).CallDeferred();
                return;
            }

            // Static image (PNG / JPG / WebP / BMP)
            var loadedImg = await Task.Run(() => DecodeStaticImage(bytes, resolvedUrl)).ConfigureAwait(false);
            Callable.From(() =>
            {
                if (generation != _renderGeneration || !IsInstanceValid(texRect) || !IsInstanceValid(statusLabel))
                    return;

                if (loadedImg == null || loadedImg.IsEmpty())
                {
                    statusLabel.Text = $"Unsupported image format ({Path.GetFileName(rawUrl)})";
                    statusLabel.AddThemeColorOverride("font_color", new Color("#B88B73"));
                    return;
                }

                var tex = ImageTexture.CreateFromImage(loadedImg);
                ApplySizedTexture(texRect, tex, loadedImg.GetWidth(), loadedImg.GetHeight());
                statusLabel.Visible = false;
            }).CallDeferred();
        }
        catch (Exception ex)
        {
            GD.Print($"[ChangelogModalUI] Media load failed for '{rawUrl}': {ex.Message}");
            Callable.From(() =>
            {
                if (generation != _renderGeneration || !IsInstanceValid(statusLabel)) return;
                statusLabel.Text = $"Could not load media ({Path.GetFileName(rawUrl)})";
                statusLabel.AddThemeColorOverride("font_color", new Color("#B88B73"));
            }).CallDeferred();
        }
    }

    private void ApplySizedTexture(TextureRect texRect, Texture2D tex, int srcW, int srcH)
    {
        float maxW = _scrollContainer != null && _scrollContainer.Size.X > 200f
            ? Mathf.Min(860f, _scrollContainer.Size.X - 48f)
            : 820f;
        const float maxH = 420f;

        float scale = Mathf.Min(1f, Mathf.Min(maxW / Mathf.Max(1, srcW), maxH / Mathf.Max(1, srcH)));
        float dispW = Mathf.Max(120f, srcW * scale);
        float dispH = Mathf.Max(80f, srcH * scale);

        texRect.Texture = tex;
        texRect.CustomMinimumSize = new Vector2(dispW, dispH);
        texRect.Visible = true;
    }

    private static Image? DecodeStaticImage(byte[] bytes, string url)
    {
        var img = new Image();
        string lower = url.ToLowerInvariant();

        // Check magic bytes first
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return img.LoadPngFromBuffer(bytes) == Error.Ok ? img : null;
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return img.LoadJpgFromBuffer(bytes) == Error.Ok ? img : null;
        if (bytes.Length >= 12 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[8] == (byte)'W' && bytes[9] == (byte)'E')
            return img.LoadWebpFromBuffer(bytes) == Error.Ok ? img : null;
        if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            return img.LoadBmpFromBuffer(bytes) == Error.Ok ? img : null;

        // Fallback by extension / try all
        if (lower.EndsWith(".png") && img.LoadPngFromBuffer(bytes) == Error.Ok) return img;
        if ((lower.EndsWith(".jpg") || lower.EndsWith(".jpeg")) && img.LoadJpgFromBuffer(bytes) == Error.Ok) return img;
        if (lower.EndsWith(".webp") && img.LoadWebpFromBuffer(bytes) == Error.Ok) return img;
        if (img.LoadPngFromBuffer(bytes) == Error.Ok) return img;
        if (img.LoadJpgFromBuffer(bytes) == Error.Ok) return img;
        if (img.LoadWebpFromBuffer(bytes) == Error.Ok) return img;
        return null;
    }

    private static async Task<byte[]?> FetchMediaBytesAsync(string rawUrl, string resolvedUrl)
    {
        // 1. Local file check (for relative paths during local dev or bundled screenshots)
        if (!resolvedUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !resolvedUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            string resPath = rawUrl.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
                ? ProjectSettings.GlobalizePath(rawUrl)
                : rawUrl;
            if (File.Exists(resPath))
                return await File.ReadAllBytesAsync(resPath).ConfigureAwait(false);

            string projectRoot = Directory.GetParent(ProjectSettings.GlobalizePath("res://").TrimEnd('/', '\\'))?.FullName ?? "";
            string[] localCandidates =
            {
                Path.Combine(projectRoot, "docs", rawUrl),
                Path.Combine(projectRoot, "web", "public", "screenshots", Path.GetFileName(rawUrl)),
                Path.Combine(projectRoot, "web", "public", rawUrl.TrimStart('/'))
            };
            foreach (string cand in localCandidates)
            {
                if (!string.IsNullOrEmpty(cand) && File.Exists(cand))
                    return await File.ReadAllBytesAsync(cand).ConfigureAwait(false);
            }

            // Fallback: try web host screenshots directory
            resolvedUrl = $"{DefaultWebsiteUrl.TrimEnd('/')}/screenshots/{Uri.EscapeDataString(Path.GetFileName(rawUrl))}";
        }

        // 2. Disk cache check
        string cacheDir = Path.Combine(ProjectSettings.GlobalizePath("user://cache"), "changelog_media");
        try { Directory.CreateDirectory(cacheDir); } catch { }

        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(resolvedUrl))).ToLowerInvariant();
        string ext = Path.GetExtension(new Uri(resolvedUrl).AbsolutePath);
        if (string.IsNullOrEmpty(ext) || ext.Length > 6) ext = ".bin";
        string cachePath = Path.Combine(cacheDir, hash + ext);

        if (File.Exists(cachePath))
        {
            try { return await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false); }
            catch { }
        }

        // 3. Remote HTTP fetch
        using var response = await MediaHttpClient.GetAsync(resolvedUrl).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        byte[] data = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        if (data.Length > 0 && data.Length <= 25 * 1024 * 1024)
        {
            try { await File.WriteAllBytesAsync(cachePath, data).ConfigureAwait(false); }
            catch { }
        }
        return data;
    }

    private static List<ContentBlock> ParseMarkdownIntoBlocks(string markdown)
    {
        var blocks = new List<ContentBlock>();
        if (string.IsNullOrEmpty(markdown)) return blocks;

        string normalized = markdown.Replace("\r\n", "\n").Replace("\r", "\n");
        string[] lines = normalized.Split('\n');
        var textSb = new StringBuilder();
        bool inCodeBlock = false;

        void FlushText()
        {
            string t = textSb.ToString().Trim();
            if (!string.IsNullOrEmpty(t))
            {
                blocks.Add(new ContentBlock { IsMedia = false, MarkdownText = t });
            }
            textSb.Clear();
        }

        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inCodeBlock = !inCodeBlock;
                textSb.AppendLine(line);
                continue;
            }

            if (!inCodeBlock)
            {
                // Also unwrap accidental bullet prefixes like "* ![alt](url)" produced by release generators
                string imgCandidate = Regex.Replace(trimmed, @"^[-*+•]\s+(?=!\[)", "");
                var imgMatch = StandaloneImageRegex.Match(imgCandidate);
                if (imgMatch.Success)
                {
                    FlushText();
                    blocks.Add(new ContentBlock
                    {
                        IsMedia = true,
                        MediaAlt = imgMatch.Groups[1].Value.Trim(),
                        MediaUrl = imgMatch.Groups[2].Value.Trim()
                    });
                    continue;
                }
            }

            textSb.AppendLine(line);
        }

        FlushText();
        return blocks;
    }

    public static string ConvertMarkdownToBbcode(string markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return "";

        string normalized = markdown.Replace("\r\n", "\n").Replace("\r", "\n");
        string[] lines = normalized.Split('\n');
        var sb = new StringBuilder();
        bool inCodeBlock = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();

            // Fenced code blocks (```)
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCodeBlock)
                {
                    inCodeBlock = true;
                    sb.Append("[color=#A9C8E8][code]");
                }
                else
                {
                    inCodeBlock = false;
                    sb.AppendLine("[/code][/color]");
                }
                continue;
            }

            if (inCodeBlock)
            {
                sb.AppendLine(line);
                continue;
            }

            // Blank line
            if (trimmed.Length == 0)
            {
                sb.AppendLine();
                continue;
            }

            // Gracefully unwrap accidental "* ## Header" or "- ---"
            string unwrapped = Regex.Replace(trimmed, @"^[-*•]\s+(?=(?:#{1,6}\s+|(?:---+|===+|\*\*\*+|___+)$))", "");

            // Horizontal rule / separator (---, ***, ___, ===)
            if (Regex.IsMatch(unwrapped, @"^(?:-{3,}|={3,}|\*{3,}|_{3,})$"))
            {
                sb.AppendLine("[color=#32433E]━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━[/color]");
                continue;
            }

            // Headers (# to ######) — Colus font for crisp Deadlock typography
            var headerMatch = Regex.Match(unwrapped, @"^(#{1,6})\s+(.+)$");
            if (headerMatch.Success)
            {
                int level = headerMatch.Groups[1].Value.Length;
                string title = FormatInlineMarkdownToBbcode(headerMatch.Groups[2].Value.Trim());
                string formattedHeader = level switch
                {
                    1 => $"[font={ColusFontPath}][font_size=26][color=#F2E2C4]{title}[/color][/font_size][/font]",
                    2 => $"[font={ColusFontPath}][font_size=23][color=#F0B254]{title}[/color][/font_size][/font]",
                    3 => $"[font={ColusFontPath}][font_size=21][color=#EFDEBF]{title}[/color][/font_size][/font]",
                    4 => $"[font={ColusFontPath}][font_size=18][color=#8CC2A5]{title}[/color][/font_size][/font]",
                    _ => $"[font={ColusFontPath}][font_size=16][color=#A6B8B1]{title}[/color][/font_size][/font]"
                };
                sb.AppendLine(formattedHeader);
                continue;
            }

            // Blockquote (> ...)
            var quoteMatch = Regex.Match(trimmed, @"^>\s?(.*)$");
            if (quoteMatch.Success)
            {
                string quoteText = FormatInlineMarkdownToBbcode(quoteMatch.Groups[1].Value);
                sb.AppendLine($"[color=#9BB0A8]│ {quoteText}[/color]");
                continue;
            }

            // Ordered list (1. item)
            var orderedMatch = Regex.Match(line, @"^(\s*)(\d+)\.\s+(.+)$");
            if (orderedMatch.Success)
            {
                int indentSpaces = orderedMatch.Groups[1].Value.Replace("\t", "  ").Length;
                string indent = indentSpaces >= 2 ? new string(' ', Math.Min(indentSpaces, 8)) : "";
                string num = orderedMatch.Groups[2].Value;
                string itemText = FormatInlineMarkdownToBbcode(orderedMatch.Groups[3].Value);
                sb.AppendLine($"{indent}[color=#F0B254]{num}.[/color] {itemText}");
                continue;
            }

            // Unordered list (*, -, +, •)
            var bulletMatch = Regex.Match(line, @"^(\s*)[-*+•]\s+(.+)$");
            if (bulletMatch.Success)
            {
                int indentSpaces = bulletMatch.Groups[1].Value.Replace("\t", "  ").Length;
                string itemText = FormatInlineMarkdownToBbcode(bulletMatch.Groups[2].Value);
                if (indentSpaces >= 2)
                {
                    string indent = new string(' ', Math.Min(indentSpaces + 2, 10));
                    sb.AppendLine($"{indent}[color=#8FA39B]◦[/color] {itemText}");
                }
                else
                {
                    sb.AppendLine($"[color=#7DA88F]•[/color] {itemText}");
                }
                continue;
            }

            // Regular paragraph line
            sb.AppendLine(FormatInlineMarkdownToBbcode(line));
        }

        if (inCodeBlock)
        {
            sb.Append("[/code][/color]");
        }

        return sb.ToString().TrimEnd();
    }

    private static string FormatInlineMarkdownToBbcode(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        // Protect inline code spans so *, _, [, ] inside `code` are not parsed as formatting
        var codeSpans = new List<string>();
        string result = Regex.Replace(text, @"`([^`]+?)`", m =>
        {
            int idx = codeSpans.Count;
            codeSpans.Add($"[color=#A9C8E8]{m.Groups[1].Value}[/color]");
            return $"\u0000CODE{idx}\u0000";
        });

        // Inline images ![alt](url) -> clickable link fallback when embedded mid-sentence
        result = Regex.Replace(result, @"!\[([^\]]*)\]\(([^)]+?)\)", m =>
        {
            string label = string.IsNullOrWhiteSpace(m.Groups[1].Value) ? "View Image" : m.Groups[1].Value;
            return $"[url={m.Groups[2].Value}][color=#78B8F0][{label}][/color][/url]";
        });

        // Links [text](url)
        result = Regex.Replace(result, @"\[([^\]]+?)\]\(([^)]+?)\)", "[url=$2][color=#78B8F0]$1[/color][/url]");

        // Bare URLs (e.g. https://discord.gg/...)
        result = BareUrlRegex.Replace(result, "[url=$1][color=#78B8F0]$1[/color][/url]");

        // Bold + Italic (***text***)
        result = Regex.Replace(result, @"\*\*\*(.+?)\*\*\*", "[color=#FAF4E6][b][i]$1[/i][/b][/color]");

        // Bold (**text** or __text__) — subtle ivory brighten so bold pops cleanly in Dahlia
        result = Regex.Replace(result, @"\*\*(.+?)\*\*", "[color=#FAF4E6][b]$1[/b][/color]");
        result = Regex.Replace(result, @"(?<!\w)__(.+?)__(?!\w)", "[color=#FAF4E6][b]$1[/b][/color]");

        // Italic (*text* or _text_ bounded by non-word chars to preserve snake_case)
        result = Regex.Replace(result, @"\*(.+?)\*", "[i]$1[/i]");
        result = Regex.Replace(result, @"(?<!\w)_(.+?)_(?!\w)", "[i]$1[/i]");

        // Strikethrough (~~text~~)
        result = Regex.Replace(result, @"~~(.+?)~~", "[s]$1[/s]");

        // Restore inline code spans
        for (int i = 0; i < codeSpans.Count; i++)
        {
            result = result.Replace($"\u0000CODE{i}\u0000", codeSpans[i]);
        }

        return result;
    }

    private void OnWebsiteClicked()
    {
        OS.ShellOpen(_websiteUrl);
    }

    private void OnDiscordClicked()
    {
        OS.ShellOpen(_discordUrl);
    }

    private void OnMetaClicked(Variant meta)
    {
        if (meta.VariantType == Variant.Type.String)
        {
            OS.ShellOpen(meta.AsString());
        }
    }

    private void OnMetaHoverStarted(Variant meta)
    {
        Input.SetDefaultCursorShape(Input.CursorShape.PointingHand);
    }

    private void OnMetaHoverEnded(Variant meta)
    {
        Input.SetDefaultCursorShape(Input.CursorShape.Arrow);
    }

    public void Open(bool forceRefresh = false)
    {
        ApplyResponsiveSize();
        Visible = true;
        MoveToFront();
        MarkVersionAsRead(_activeVersion);
        MarkAppVersionSeen();
        StudioUIManager.Instance?.UpdateNewsBadgeState();
        _ = RefreshFeedAsync(forceRefresh);
    }

    public void Close()
    {
        Visible = false;
        EmitSignal(SignalName.DialogClosed);
    }

    public static string GetNormalizedLocalVersion()
    {
        string local = UpdateChecker.GetLocalVersion();
        if (string.IsNullOrWhiteSpace(local))
        {
            return CurrentVersion;
        }
        local = local.Trim();
        return local.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? local : $"v{local}";
    }

    /// <summary>
    /// Evaluates at startup whether the application was updated since the last launch
    /// (via either the in-app updater or a manual update) and should automatically show the changelog once.
    /// Must be called before first-run settings are written so fresh installs are not treated as updates.
    /// </summary>
    public static bool EvaluatePendingUpdateAutoOpen()
    {
        string currentVersion = GetNormalizedLocalVersion();

        if (UpdateChecker.IsPostUpdateLaunch)
        {
            return true;
        }

        var config = new ConfigFile();
        bool configExists = config.Load(ConfigPath) == Error.Ok;
        if (!configExists)
        {
            MarkAppVersionSeen(currentVersion);
            return false;
        }

        string lastSeen = (string)config.GetValue(ConfigSection, LastSeenAppVersionKey, "");
        if (string.IsNullOrWhiteSpace(lastSeen))
        {
            string lastRead = (string)config.GetValue(ConfigSection, ConfigKey, "");
            if (currentVersion.Equals(lastRead, StringComparison.OrdinalIgnoreCase))
            {
                MarkAppVersionSeen(currentVersion);
                return false;
            }
            return true;
        }

        if (SemanticVersion.TryParse(currentVersion, out var currentSemVer) &&
            SemanticVersion.TryParse(lastSeen, out var lastSeenSemVer))
        {
            if (currentSemVer > lastSeenSemVer)
            {
                return true;
            }
            if (currentSemVer < lastSeenSemVer)
            {
                MarkAppVersionSeen(currentVersion);
            }
            return false;
        }

        return !currentVersion.Equals(lastSeen, StringComparison.OrdinalIgnoreCase);
    }

    public static void MarkAppVersionSeen(string? targetVersion = null)
    {
        string effectiveVersion = string.IsNullOrWhiteSpace(targetVersion)
            ? GetNormalizedLocalVersion()
            : targetVersion.Trim();
        var config = new ConfigFile();
        config.Load(ConfigPath);
        config.SetValue(ConfigSection, LastSeenAppVersionKey, effectiveVersion);
        config.Save(ConfigPath);
    }

    public static bool HasUnreadChangelog(string? targetVersion = null)
    {
        string effectiveVersion = string.IsNullOrWhiteSpace(targetVersion)
            ? GetNormalizedLocalVersion()
            : targetVersion;
        var config = new ConfigFile();
        if (config.Load(ConfigPath) == Error.Ok)
        {
            string lastRead = (string)config.GetValue(ConfigSection, ConfigKey, "");
            return !effectiveVersion.Equals(lastRead, StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    public static void MarkVersionAsRead(string? targetVersion = null)
    {
        string effectiveVersion = string.IsNullOrWhiteSpace(targetVersion)
            ? GetNormalizedLocalVersion()
            : targetVersion;
        var config = new ConfigFile();
        config.Load(ConfigPath);
        config.SetValue(ConfigSection, ConfigKey, effectiveVersion);
        config.Save(ConfigPath);
    }
}
