using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using SumoLogicChat.Models;
using SumoLogicChat.Services;

namespace SumoLogicChat.UI;

public sealed class MainForm : Form
{
    private AppSettings _settings = SettingsStore.Load();
    private readonly List<ChatSession> _sessions = SessionStore.LoadAll();
    private ChatSession? _current;
    private bool _busy;
    private bool _webReady;
    private CancellationTokenSource? _cts;

    private readonly ListBox _list = new() { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 46, BorderStyle = BorderStyle.None, IntegralHeight = false };
    private readonly Button _newBtn = new() { Text = "＋  New chat", Dock = DockStyle.Top, Height = 40, FlatStyle = FlatStyle.Flat };
    private readonly Button _renameBtn = new() { Text = "Rename", Dock = DockStyle.Fill };
    private readonly Button _deleteBtn = new() { Text = "Delete", Dock = DockStyle.Fill };
    private readonly ComboBox _providerBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210 };
    private readonly ComboBox _modelBox = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 250 };
    private readonly Button _settingsBtn = new() { Text = "⚙ Settings", AutoSize = true };
    private readonly Button _exportBtn = new() { Text = "Export…", AutoSize = true };
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly TextBox _input = new() { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Font = new Font("Segoe UI", 10.5f) };
    private readonly Button _sendBtn = new() { Text = "Send", Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(91, 75, 213), ForeColor = Color.White };
    private readonly Button _stopBtn = new() { Text = "Stop", Dock = DockStyle.Fill, Visible = false };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 28, ForeColor = Color.DimGray, Padding = new Padding(8, 5, 0, 0), AutoEllipsis = true, BackColor = Color.FromArgb(238, 240, 247) };
    private bool _loadingProvider;

    private sealed class Step
    {
        public double StartSec;
        public string Text = "";
    }
    private readonly List<Step> _steps = new();
    private DateTime _runStart;

    public MainForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Sumo Logic Chat";
        Size = new Size(1200, 760);
        MinimumSize = new Size(900, 540);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        BuildLayout();
        Wire();
        ResumeLayout(false);
        PerformLayout();
        Shown += async (_, _) => await InitWebAsync();
        FormClosing += (_, _) => _cts?.Cancel();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var wa = Screen.FromControl(this).WorkingArea;
        if (Width > wa.Width || Height > wa.Height)
        {
            Size = new Size(Math.Min(Width, wa.Width), Math.Min(Height, wa.Height));
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
        }
        // Row height follows the (already DPI-scaled) font so the second line is never clipped.
        _list.ItemHeight = Font.Height * 2 + 16;
    }

    private void BuildLayout()
    {
        // Left: sessions
        var left = new Panel { Dock = DockStyle.Left, Width = 270, Padding = new Padding(8), BackColor = Color.FromArgb(238, 240, 247) };
        _newBtn.BackColor = Color.White;
        var buttons = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 36, ColumnCount = 2 };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        buttons.Controls.Add(_renameBtn, 0, 0);
        buttons.Controls.Add(_deleteBtn, 1, 0);
        var listHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 8) };
        listHost.Controls.Add(_list);
        left.Controls.Add(listHost);
        left.Controls.Add(buttons);
        left.Controls.Add(_newBtn);

        // Right: toolbar, chat, input
        var right = new Panel { Dock = DockStyle.Fill };
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
            Padding = new Padding(8, 8, 8, 8), BackColor = Color.White
        };
        foreach (var b in new[] { _settingsBtn, _exportBtn })
        {
            b.AutoSize = false;
            b.Size = new Size(b == _settingsBtn ? 104 : 84, 25);
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Color.White;
            b.FlatAppearance.BorderColor = Color.FromArgb(205, 209, 224);
            b.Margin = new Padding(6, 1, 0, 0);
            b.UseVisualStyleBackColor = false;
        }
        _providerBox.Margin = new Padding(4, 2, 8, 0);
        _modelBox.Margin = new Padding(4, 2, 4, 0);
        bar.Controls.Add(new Label { Text = "AI", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
        bar.Controls.Add(_providerBox);
        bar.Controls.Add(new Label { Text = "Model", AutoSize = true, Margin = new Padding(8, 6, 0, 0) });
        bar.Controls.Add(_modelBox);
        bar.Controls.Add(_settingsBtn);
        bar.Controls.Add(_exportBtn);

        var inputHost = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 92, ColumnCount = 2, Padding = new Padding(8) };
        inputHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inputHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        var btnHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0) };
        btnHost.Controls.Add(_sendBtn);
        btnHost.Controls.Add(_stopBtn);
        inputHost.Controls.Add(_input, 0, 0);
        inputHost.Controls.Add(btnHost, 1, 0);

        right.Controls.Add(_web);          // Fill first so edges dock around it
        right.Controls.Add(inputHost);
        right.Controls.Add(bar);

        Controls.Add(right);
        Controls.Add(left);
        Controls.Add(_status);
        _sendBtn.FlatAppearance.BorderSize = 0;
        _newBtn.FlatAppearance.BorderColor = Color.FromArgb(205, 209, 224);
    }

    private void Wire()
    {
        _providerBox.Items.AddRange(Providers.All.Cast<object>().ToArray());
        LoadProviderUi();

        _providerBox.SelectedIndexChanged += (_, _) =>
        {
            if (_loadingProvider) return;
            _settings.ActiveProvider = (string)_providerBox.SelectedItem!;
            SettingsStore.Save(_settings);
            LoadProviderUi();
        };
        _modelBox.Leave += (_, _) => SaveModel();
        _modelBox.SelectionChangeCommitted += (_, _) => BeginInvoke(SaveModel);

        _newBtn.Click += (_, _) => NewChat();
        _deleteBtn.Click += (_, _) => DeleteCurrent();
        _renameBtn.Click += (_, _) => RenameCurrent();
        _exportBtn.Click += (_, _) => ExportCurrent();
        _settingsBtn.Click += (_, _) => OpenSettings();
        _sendBtn.Click += async (_, _) => await SendAsync();
        _stopBtn.Click += (_, _) => _cts?.Cancel();
        _input.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                await SendAsync();
            }
        };

        _list.DrawItem += DrawSessionItem;
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedItem is ChatSession s && s != _current)
            {
                _current = s;
                Render(stick: true);
            }
        };
        RefreshList();
    }

    private async Task InitWebAsync()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.WebView);
            var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebView);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            core.NavigationCompleted += (_, _) =>
            {
                if (_webReady) return;
                _webReady = true;
                Render(stick: true);
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!_webReady) return; // initial shell load
                e.Cancel = true;
                OpenExternal(e.Uri);
            };
            core.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
            core.WebMessageReceived += (_, e) =>
            {
                var text = e.TryGetWebMessageAsString();
                if (!string.IsNullOrWhiteSpace(text)) { _input.Text = text; _input.Focus(); _input.SelectionStart = _input.TextLength; }
            };
            _web.NavigateToString(ChatRenderer.Shell);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("InitWebAsync", ex);
            MessageBox.Show(this, "The chat view needs the Microsoft Edge WebView2 Runtime.\n\n" + ex.Message +
                "\n\nInstall it from https://developer.microsoft.com/microsoft-edge/webview2/", "WebView2 unavailable",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void OpenExternal(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
        {
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
        }
    }

    // ---------- rendering ----------

    private async void Render(bool stick = false)
    {
        if (!_webReady || _web.CoreWebView2 == null) return;
        try
        {
            var html = ChatRenderer.Render(_current);
            await _web.CoreWebView2.ExecuteScriptAsync($"setContent({JsonSerializer.Serialize(html)},{(stick ? "true" : "false")});");
            await PushProgressAsync();
        }
        catch { /* view disposed during shutdown */ }
    }

    // Sends the live activity feed (steps + start time) to the chat view, which animates the elapsed timers itself.
    private async Task PushProgressAsync()
    {
        if (!_webReady || _web.CoreWebView2 == null) return;
        try
        {
            var payload = _busy
                ? JsonSerializer.Serialize(new { elapsed = (DateTime.UtcNow - _runStart).TotalSeconds, steps = _steps.Select(s => new { s = s.StartSec, t = s.Text }) })
                : "null";
            await _web.CoreWebView2.ExecuteScriptAsync($"setProgress({payload});");
        }
        catch { }
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        if (!_busy || string.IsNullOrEmpty(text)) return;

        var now = (DateTime.UtcNow - _runStart).TotalSeconds;
        var last = _steps.Count > 0 ? _steps[^1] : null;
        // Polling updates ("Sumo search running… N messages") rewrite one line instead of flooding the feed.
        if (last != null && last.Text.StartsWith("Sumo search ", StringComparison.Ordinal) && text.StartsWith("Sumo search ", StringComparison.Ordinal))
            last.Text = text;
        else if (last == null || last.Text != text)
            _steps.Add(new Step { StartSec = now, Text = text });
        else return;
        _ = PushProgressAsync();
    }

    // ---------- sessions ----------

    private void RefreshList()
    {
        var selected = _current;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var s in _sessions.OrderByDescending(s => s.Updated)) _list.Items.Add(s);
        _list.EndUpdate();
        if (selected != null && _list.Items.Contains(selected)) _list.SelectedItem = selected;
    }

    private void DrawSessionItem(object? sender, DrawItemEventArgs e)
    {
        e.DrawBackground();
        if (e.Index < 0) return;
        var s = (ChatSession)_list.Items[e.Index];
        var selected = (e.State & DrawItemState.Selected) != 0;
        using var back = new SolidBrush(selected ? Color.FromArgb(91, 75, 213) : Color.FromArgb(238, 240, 247));
        e.Graphics.FillRectangle(back, e.Bounds);
        var fg = selected ? Color.White : Color.FromArgb(31, 35, 48);
        var sub = selected ? Color.FromArgb(220, 216, 250) : Color.Gray;
        using var bold = new Font(Font, FontStyle.Bold);
        var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Left;
        var lineH = Font.Height + 2;
        var x = e.Bounds.X + 8;
        var w = e.Bounds.Width - 16;
        TextRenderer.DrawText(e.Graphics, s.Title, bold, new Rectangle(x, e.Bounds.Y + 6, w, lineH), fg, flags);
        var count = s.Messages.Count(m => m.Role == ChatRole.User);
        TextRenderer.DrawText(e.Graphics, $"{s.Updated:dd MMM HH:mm} · {count} question{(count == 1 ? "" : "s")}", Font,
            new Rectangle(x, e.Bounds.Y + 6 + lineH + 2, w, lineH), sub, flags);
    }

    private ChatSession NewChat()
    {
        // Reuse an existing empty chat instead of piling up blanks.
        var empty = _sessions.FirstOrDefault(s => s.Messages.Count == 0);
        if (empty == null)
        {
            empty = new ChatSession();
            _sessions.Add(empty);
        }
        _current = empty;
        RefreshList();
        Render(stick: true);
        _input.Focus();
        return empty;
    }

    private void DeleteCurrent()
    {
        if (_current == null || _busy) return;
        if (MessageBox.Show(this, $"Delete \"{_current.Title}\"?", "Delete chat", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        SessionStore.Delete(_current);
        _sessions.Remove(_current);
        _current = null;
        RefreshList();
        Render(stick: true);
    }

    private void RenameCurrent()
    {
        if (_current == null) return;
        var name = PromptDialog.Show(this, "Rename chat", "Chat title:", _current.Title);
        if (string.IsNullOrWhiteSpace(name)) return;
        _current.Title = name.Trim();
        _current.TitleLocked = true;
        SessionStore.Save(_current);
        RefreshList();
    }

    private void ExportCurrent()
    {
        if (_current == null || _current.Messages.Count == 0) return;
        using var dlg = new SaveFileDialog
        {
            Filter = "Markdown (*.md)|*.md",
            FileName = string.Concat(_current.Title.Where(c => !Path.GetInvalidFileNameChars().Contains(c))) + ".md"
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) File.WriteAllText(dlg.FileName, ChatRenderer.ToMarkdown(_current));
    }

    // ---------- settings / providers ----------

    private void LoadProviderUi()
    {
        _loadingProvider = true;
        _providerBox.SelectedItem = _settings.ActiveProvider;
        var ps = _settings.GetProvider(_settings.ActiveProvider);
        _modelBox.Items.Clear();
        _modelBox.Text = ps.Model;
        _loadingProvider = false;
    }

    private void SaveModel()
    {
        var ps = _settings.GetProvider(_settings.ActiveProvider);
        var m = _modelBox.Text.Trim();
        if (m == ps.Model) return;
        ps.Model = m;
        SettingsStore.Save(_settings);
    }

    private void OpenSettings()
    {
        using var dlg = new SettingsForm(_settings);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _settings = dlg.Result;
        SettingsStore.Save(_settings);
        LoadProviderUi();
        SetStatus("Settings saved.");
    }

    // ---------- chatting ----------

    private async Task SendAsync()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 || _busy) return;
        SaveModel();

        var session = _current ?? NewChat();
        if (!_sessions.Contains(session)) _sessions.Add(session);
        _input.Clear();
        _steps.Clear();
        _runStart = DateTime.UtcNow;
        SetBusy(true);
        SetStatus("Starting…");
        _cts = new CancellationTokenSource();
        var agent = new ChatAgent(_settings);
        try
        {
            await agent.RunAsync(session, text, () =>
            {
                RefreshList();
                if (session == _current) Render();
            }, SetStatus, _cts.Token);
            if (agent.SettingsDirty) SettingsStore.Save(_settings);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            _steps.Clear();
            SetStatus("");
            _input.Focus();
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _sendBtn.Visible = !busy;
        _stopBtn.Visible = busy;
        _newBtn.Enabled = !busy;
        _deleteBtn.Enabled = !busy;
        _list.Enabled = !busy;
        _ = PushProgressAsync();
    }
}

internal static class PromptDialog
{
    public static string? Show(IWin32Window owner, string title, string label, string value)
    {
        using var f = new Form
        {
            Text = title, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ClientSize = new Size(420, 110), Font = new Font("Segoe UI", 9.5f)
        };
        var lbl = new Label { Text = label, Left = 12, Top = 12, AutoSize = true };
        var box = new TextBox { Left = 12, Top = 36, Width = 396, Text = value };
        var ok = new Button { Text = "OK", Left = 248, Top = 70, Width = 78, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 332, Top = 70, Width = 78, DialogResult = DialogResult.Cancel };
        f.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}
