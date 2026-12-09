using SumoLogicChat.Models;
using SumoLogicChat.Services;
using SumoLogicChat.Services.Llm;
using SumoLogicChat.Services.Sumo;

namespace SumoLogicChat.UI;

public sealed class SettingsForm : Form
{
    private static readonly string[] SumoEndpoints =
    {
        "https://api.au.sumologic.com",
        "https://api.sumologic.com",
        "https://api.us2.sumologic.com",
        "https://api.eu.sumologic.com",
        "https://api.ca.sumologic.com",
        "https://api.ch.sumologic.com",
        "https://api.de.sumologic.com",
        "https://api.esc.sumologic.com",
        "https://api.jp.sumologic.com",
        "https://api.kr.sumologic.com",
        "https://api.fed.sumologic.com"
    };

    private readonly AppSettings _s;
    private readonly TextBox _idVar = new() { Dock = DockStyle.Fill };
    private readonly TextBox _keyVar = new() { Dock = DockStyle.Fill };
    private readonly Label _idStatus = StatusLabel();
    private readonly Label _keyStatus = StatusLabel();
    private readonly ComboBox _endpoint = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly Button _sumoTest = new() { Text = "Test Sumo Logic connection", AutoSize = true };
    private readonly Label _sumoResult = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    private readonly Dictionary<string, ProviderPanel> _panels = new();
    private readonly NumericUpDown _maxMsgs = Num(5, 500), _maxChars = Num(200, 20000), _maxResult = Num(5000, 400000),
        _timeout = Num(15, 1800), _steps = Num(1, 30);

    public AppSettings Result => _s;

    public SettingsForm(AppSettings settings)
    {
        _s = settings.Clone();
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Settings";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(740, 600);
        MinimumSize = new Size(740, 520);
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.Sizable;

        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
        tabs.TabPages.Add(BuildSumoTab());
        tabs.TabPages.Add(BuildProvidersTab());
        tabs.TabPages.Add(BuildBehaviorTab());

        var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Width = 90, Height = 30 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90, Height = 30 };
        ok.Click += (_, _) => Collect();
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 48, Padding = new Padding(10, 8, 10, 4) };
        bottom.Controls.Add(cancel);
        bottom.Controls.Add(ok);
        var hint = new Label
        {
            Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(12, 6, 8, 0), ForeColor = Color.DimGray,
            Text = "Only the NAMES of your environment variables are stored (in %APPDATA%\\SumoLogicChat). Keys are read from Windows at run time and never saved."
        };

        Controls.Add(tabs);
        Controls.Add(hint);
        Controls.Add(bottom);
        AcceptButton = ok;
        CancelButton = cancel;
        ResumeLayout(false);
        PerformLayout();
    }

    private static Label StatusLabel() => new() { AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Color.DimGray, Padding = new Padding(0, 6, 0, 0) };

    private static NumericUpDown Num(int min, int max) => new() { Minimum = min, Maximum = max, Width = 110 };

    private TabPage BuildSumoTab()
    {
        var page = new TabPage("Sumo Logic") { Padding = new Padding(12) };
        var t = NewTable();
        _idVar.Text = _s.SumoAccessIdVar;
        _keyVar.Text = _s.SumoAccessKeyVar;
        _endpoint.Items.AddRange(SumoEndpoints);
        _endpoint.Text = _s.SumoApiBase;

        _idVar.TextChanged += (_, _) => _idStatus.Text = SecretResolver.Describe(_idVar.Text);
        _keyVar.TextChanged += (_, _) => _keyStatus.Text = SecretResolver.Describe(_keyVar.Text);
        _idStatus.Text = SecretResolver.Describe(_idVar.Text);
        _keyStatus.Text = SecretResolver.Describe(_keyVar.Text);

        AddRow(t, "Access ID variable", _idVar, _idStatus);
        AddRow(t, "Access Key variable", _keyVar, _keyStatus);
        AddRow(t, "API endpoint", _endpoint, new Label { Text = "AU = Sydney", AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 6, 0, 0) });
        _endpoint.Leave += (_, _) => _endpoint.Text = SumoClient.NormalizeBase(_endpoint.Text);

        var note = new Label
        {
            AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Color.DimGray, Padding = new Padding(0, 10, 0, 6),
            Text = "The API endpoint depends on the region in your Sumo Logic login URL: service.au.sumologic.com → https://api.au.sumologic.com " +
                   "(US1 is service.sumologic.com → api.sumologic.com). You can paste your normal Sumo URL here (e.g. https://service.au.sumologic.com/home) " +
                   "and it is converted automatically."
        };
        t.Controls.Add(note, 0, t.RowCount); t.SetColumnSpan(note, 3); t.RowCount++;

        _sumoTest.Click += async (_, _) => await TestSumoAsync();
        t.Controls.Add(_sumoTest, 0, t.RowCount); t.SetColumnSpan(_sumoTest, 3); t.RowCount++;
        t.Controls.Add(_sumoResult, 0, t.RowCount); t.SetColumnSpan(_sumoResult, 3); t.RowCount++;

        page.Controls.Add(t);
        return page;
    }

    private TabPage BuildProvidersTab()
    {
        var page = new TabPage("AI providers") { Padding = new Padding(8) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        foreach (var name in Providers.All)
        {
            var p = new ProviderPanel(name, _s.GetProvider(name));
            _panels[name] = p;
            flow.Controls.Add(p);
        }
        page.Controls.Add(flow);
        page.Resize += (_, _) => { foreach (var p in _panels.Values) p.Width = Math.Max(500, flow.ClientSize.Width - 28); };
        return page;
    }

    private TabPage BuildBehaviorTab()
    {
        var page = new TabPage("Behavior") { Padding = new Padding(12) };
        var t = NewTable();
        _maxMsgs.Value = Math.Clamp(_s.MaxMessagesPerSearch, 5, 500);
        _maxChars.Value = Math.Clamp(_s.MaxCharsPerMessage, 200, 20000);
        _maxResult.Value = Math.Clamp(_s.MaxToolResultChars, 5000, 400000);
        _timeout.Value = Math.Clamp(_s.SearchTimeoutSeconds, 15, 1800);
        _steps.Value = Math.Clamp(_s.MaxToolSteps, 1, 30);
        AddRow(t, "Log messages per search", _maxMsgs, Hint("sent to the AI per search"));
        AddRow(t, "Max characters per message", _maxChars, Hint("longer log lines are clipped"));
        AddRow(t, "Max characters per search result", _maxResult, Hint("overall context budget per search"));
        AddRow(t, "Search timeout (seconds)", _timeout, Hint("partial results are used after this"));
        AddRow(t, "Max searches per question", _steps, Hint("agent loop limit"));
        page.Controls.Add(t);
        return page;
    }

    private static Label Hint(string text) => new() { Text = text, AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 6, 0, 0) };

    private static TableLayoutPanel NewTable()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return t;
    }

    private static void AddRow(TableLayoutPanel t, string label, Control input, Control extra)
    {
        var lbl = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 0) };
        var r = t.RowCount;
        t.RowCount++;
        t.Controls.Add(lbl, 0, r);
        input.Margin = new Padding(3, 3, 8, 3);
        t.Controls.Add(input, 1, r);
        t.Controls.Add(extra, 2, r);
    }

    private async Task TestSumoAsync()
    {
        var id = SecretResolver.Get(_idVar.Text);
        var key = SecretResolver.Get(_keyVar.Text);
        if (id == null || key == null)
        {
            SetResult(_sumoResult, false, id == null ? $"Environment variable '{_idVar.Text}' was not found." : $"Environment variable '{_keyVar.Text}' was not found.");
            return;
        }
        _sumoTest.Enabled = false;
        SetResult(_sumoResult, null, "Testing…");
        try
        {
            using var client = new SumoClient(_endpoint.Text, id, key);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var msg = await client.TestAsync(cts.Token);
            if (client.BaseUrl != SumoClient.NormalizeBase(_endpoint.Text))
            {
                _endpoint.Text = client.BaseUrl;
                msg += " (endpoint updated to the redirected deployment)";
            }
            SetResult(_sumoResult, true, msg);
        }
        catch (Exception ex) { SetResult(_sumoResult, false, ex is OperationCanceledException ? "Timed out." : ex.Message); }
        finally { _sumoTest.Enabled = true; }
    }

    internal static void SetResult(Label l, bool? ok, string text)
    {
        l.ForeColor = ok == null ? Color.DimGray : ok.Value ? Color.SeaGreen : Color.Firebrick;
        l.Text = (ok == null ? "" : ok.Value ? "✔ " : "✘ ") + text;
    }

    private void Collect()
    {
        _s.SumoAccessIdVar = _idVar.Text.Trim();
        _s.SumoAccessKeyVar = _keyVar.Text.Trim();
        _s.SumoApiBase = SumoClient.NormalizeBase(_endpoint.Text);
        foreach (var (name, panel) in _panels) _s.ProviderConfigs[name] = panel.ToSettings();
        _s.MaxMessagesPerSearch = (int)_maxMsgs.Value;
        _s.MaxCharsPerMessage = (int)_maxChars.Value;
        _s.MaxToolResultChars = (int)_maxResult.Value;
        _s.SearchTimeoutSeconds = (int)_timeout.Value;
        _s.MaxToolSteps = (int)_steps.Value;
    }
}

internal sealed class ProviderPanel : GroupBox
{
    private readonly string _provider;
    private readonly TextBox _keyVar = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 6, 0, 0) };
    private readonly ComboBox _model = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly Button _load = new() { Text = "Load models", AutoSize = true };
    private readonly TextBox _endpoint = new() { Dock = DockStyle.Fill };
    private readonly TextBox _apiVersion = new() { Dock = DockStyle.Fill };
    private readonly Button _test = new() { Text = "Test connection", AutoSize = true };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(520, 0) };
    private readonly bool _azure;

    public ProviderPanel(string provider, ProviderSettings ps)
    {
        _provider = provider;
        _azure = provider == Providers.Azure;
        Text = provider == Providers.Azure ? provider + " - use this for Microsoft Copilot-class models" : provider;
        AutoSize = false;
        Padding = new Padding(10, 6, 10, 8);
        Width = 640;

        _keyVar.Text = ps.KeyVar;
        _model.Text = ps.Model;
        _endpoint.Text = ps.Endpoint;
        _apiVersion.Text = ps.ApiVersion;
        _status.Text = SecretResolver.Describe(ps.KeyVar);
        _keyVar.TextChanged += (_, _) => _status.Text = SecretResolver.Describe(_keyVar.Text);

        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        Row(t, "API key variable", _keyVar, _status);
        if (_azure)
        {
            Row(t, "Endpoint", _endpoint, new Label { Text = "https://<resource>.openai.azure.com", AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 6, 0, 0) });
            Row(t, "Deployment name", _model, new Label { AutoSize = true });
            Row(t, "API version", _apiVersion, new Label { AutoSize = true });
        }
        else
        {
            Row(t, "Model", _model, _load);
            if (provider == Providers.OpenAI)
                Row(t, "Base URL (optional)", _endpoint, new Label { Text = "default api.openai.com/v1", AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 6, 0, 0) });
        }
        var r = t.RowCount;
        t.RowCount++;
        t.Controls.Add(_test, 0, r);
        t.Controls.Add(_result, 1, r);
        t.SetColumnSpan(_result, 2);

        _load.Click += async (_, _) => await LoadModelsAsync();
        _test.Click += async (_, _) => await TestAsync();
        Controls.Add(t);

        // A docked child inside an auto-sizing GroupBox collapses to zero width, so size the box from the table instead.
        void Fit() => Height = t.GetPreferredSize(new Size(Math.Max(300, Width - Padding.Horizontal), 0)).Height + Padding.Vertical + 22;
        _result.SizeChanged += (_, _) => Fit();
        SizeChanged += (_, _) => Fit();
        Fit();
    }

    private static void Row(TableLayoutPanel t, string label, Control input, Control extra)
    {
        var r = t.RowCount;
        t.RowCount++;
        t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 0) }, 0, r);
        input.Margin = new Padding(3, 3, 8, 3);
        t.Controls.Add(input, 1, r);
        t.Controls.Add(extra, 2, r);
    }

    public ProviderSettings ToSettings() => new()
    {
        KeyVar = _keyVar.Text.Trim(),
        Model = _model.Text.Trim(),
        Endpoint = _endpoint.Text.Trim(),
        ApiVersion = _apiVersion.Text.Trim()
    };

    private async Task LoadModelsAsync()
    {
        _load.Enabled = false;
        SettingsForm.SetResult(_result, null, "Loading models…");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var models = await LlmFactory.Create(_provider, ToSettings()).ListModelsAsync(cts.Token);
            var current = _model.Text;
            _model.Items.Clear();
            _model.Items.AddRange(models.Cast<object>().ToArray());
            _model.Text = current;
            SettingsForm.SetResult(_result, true, $"{models.Count} models available - pick one from the list.");
        }
        catch (Exception ex) { SettingsForm.SetResult(_result, false, ex.Message); }
        finally { _load.Enabled = true; }
    }

    private async Task TestAsync()
    {
        _test.Enabled = false;
        SettingsForm.SetResult(_result, null, "Testing…");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            SettingsForm.SetResult(_result, true, await LlmFactory.TestAsync(_provider, ToSettings(), cts.Token));
        }
        catch (Exception ex) { SettingsForm.SetResult(_result, false, ex is OperationCanceledException ? "Timed out." : ex.Message); }
        finally { _test.Enabled = true; }
    }
}
