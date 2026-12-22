using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ALClicker.Models;
using ALClicker.Services;

namespace ALClicker.Views;

/// <summary>
/// Компактное плавающее окно управления ALClicker.
/// Всегда поверх остальных окон по умолчанию.
/// </summary>
public partial class MainForm : Form
{
    private readonly Recorder _recorder = new();
    private readonly Player _player = new();
    private readonly ScenarioManager _scenarios = new();
    private readonly HotkeyManager _hotkeys;

    // UI
    private Button btnRecord;
    private Button btnStart;
    private Button btnStop;
    private Button btnNew;
    private Button btnSave;
    private Button btnRename;
    private Button btnDelete;
    private CheckBox chkTopMost;
    private ListBox lstScenarios;
    private ComboBox cmbSpeed;
    private ComboBox cmbRepeats;
    private TextBox txtCustom;
    private Label lblStatus;
    private Label lblEvents;
    private Label lblProgress;
    private Label lblHotkeys;

    // Состояние
    private Scenario? _editing;      // сценарий, который сейчас записывается
    private Scenario? _selected;     // выбранный в списке scenario
    private bool _suppressSelection;

    public MainForm()
    {
        _hotkeys = new HotkeyManager(this.Handle);

        Text = "ALClicker";
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(50, 50);
        Size = new Size(480, 520);
        TopMost = true;
        ShowInTaskbar = true;

        BuildUi();

        // Регистрация горячих клавиш
        bool hotkeysOk = _hotkeys.Register();
        _hotkeys.HotkeyQ += OnHotkeyQ;
        _hotkeys.HotkeyZ += OnHotkeyZ;

        // recorder events
        // Не записывать собственные клики по интерфейсу ALClicker
        _recorder.SetOwnerWindow(this.Handle);

        _recorder.EventRecorded += OnRecorderEventRecorded;
        _recorder.LimitReached += OnRecorderLimitReached;
        _recorder.StateChanged += OnRecorderStateChanged;

        // player events (marshal to UI thread)
        _player.RepeatProgress += (cur, total) =>
            Invoke(new Action(() => SetProgress(cur, total)));
        _player.StatusChanged += s => Invoke(new Action(() => { lblStatus.Text = s; }));
        _player.Completed += () => Invoke(new Action(OnPlaybackCompleted));
        _player.Stopped += () => Invoke(new Action(OnPlaybackStopped));

        RefreshScenarioList();

        lblStatus.Text = hotkeysOk ? "Готово. Горячие клавиши активны." : "Готово. Горячие клавиши не зарегистрированы (конфликт).";
        lblEvents.Text = "Событий: 0";
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Запоминаем start-положение, если есть; иначе окно уже в (50,50)
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Защита от потери несохранённой записи
        if (_editing != null && _editing.Events.Count > 0)
        {
            var res = MessageBox.Show(
                "Есть несохранённые записанные события. Сохранить сценарий перед выходом?",
                "ALClicker", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (res == DialogResult.Cancel) { e.Cancel = true; return; }
            if (res == DialogResult.Yes) { PromptSaveNewScenario(); }
        }

        StopEverything();
        _player.StopAndWait(2000);   // дождаться окончания воспроизведения перед закрытием
        _hotkeys.Dispose();
        _recorder.Dispose();
        _player.Dispose();
        _scenarios.Dispose();
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == NativeMethods.WM_HOTKEY)
            _hotkeys.OnHotkey(m.WParam);
    }

    // ---------- Построение интерфейса ----------
    private void BuildUi()
    {
        int y = 10;
        int x = 10;
        int w = ClientSize.Width - 20;
        int gap = 8;

        // --- Верхняя панель: основные кнопки ---
        var pnlTop = new FlowLayoutPanel
        {
            Location = new Point(x, y),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoScroll = false
        };

        btnRecord = CreateBtn("● Записать новый", Color.FromArgb(192, 0, 0), Color.White);
        btnRecord.Width = 120;
        btnRecord.Click += (_, _) => ToggleRecord();

        btnStart = CreateBtn("▶ Старт", Color.FromArgb(0, 140, 0), Color.White);
        btnStart.Width = 95;
        btnStart.Click += (_, _) => StartSelected();

        btnStop = CreateBtn("■ Стоп", Color.FromArgb(160, 0, 0), Color.White);
        btnStop.Width = 85;
        btnStop.Enabled = false;
        btnStop.Click += (_, _) => StopEverything();

        btnNew = CreateBtn("Новый", SystemColors.Control, SystemColors.ControlText);
        btnNew.Width = 70;
        btnNew.Click += (_, _) => NewScenario();

        btnSave = CreateBtn("Сохранить", SystemColors.Control, SystemColors.ControlText);
        btnSave.Width = 85;
        btnSave.Click += (_, _) => SaveSelected();

        pnlTop.Controls.AddRange(new Control[] { btnRecord, btnStart, btnStop, btnNew, btnSave });
        Controls.Add(pnlTop);
        y += pnlTop.Height + gap;

        // --- Always on Top ---
        chkTopMost = new CheckBox
        {
            Location = new Point(x, y),
            Size = new Size(w, 22),
            Text = "Поверх всех окон",
            Checked = true,
        };
        chkTopMost.CheckedChanged += (_, _) => TopMost = chkTopMost.Checked;
        Controls.Add(chkTopMost);
        y += 26 + gap;

        // --- Список сценариев ---
        var lblList = new Label { Location = new Point(x, y), Size = new Size(w, 18), Text = "Сохранённые сценарии:" };
        Controls.Add(lblList);
        y += 20;

        lstScenarios = new ListBox
        {
            Location = new Point(x, y),
            Size = new Size(w, 120),
            Sorted = false,
            IntegralHeight = false
        };
        lstScenarios.SelectedIndexChanged += (_, _) => OnScenarioSelected();
        Controls.Add(lstScenarios);
        y += lstScenarios.Height + gap;

        // --- Настройки выбранного сценария ---
        var pnlSet = new Panel
        {
            Location = new Point(x, y),
            Size = new Size(w, 92),
            BorderStyle = BorderStyle.FixedSingle
        };

        var lblSpeed = new Label { Location = new Point(8, 8), Size = new Size(50, 18), Text = "Скорость:" };
        cmbSpeed = new ComboBox
        {
            Location = new Point(62, 6), Size = new Size(80, 22),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        cmbSpeed.Items.AddRange(new object[] { "1.0x", "1.2x", "1.5x", "1.8x", "2.0x" });
        cmbSpeed.SelectedIndex = 0;
        cmbSpeed.SelectedIndexChanged += (_, _) => OnSettingsChanged();

        var lblRepeats = new Label { Location = new Point(150, 8), Size = new Size(60, 18), Text = "Повторы:" };
        cmbRepeats = new ComboBox
        {
            Location = new Point(212, 6), Size = new Size(95, 22),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        cmbRepeats.Items.AddRange(RepeatOptions.Presets.Select(p => (object)p.ToString()).Concat(new object[] { "Произвольное…", "Бесконечно" }).ToArray());
        cmbRepeats.SelectedIndex = 0;
        cmbRepeats.SelectedIndexChanged += (_, _) => OnRepeatsChanged();

        txtCustom = new TextBox
        {
            Location = new Point(312, 6), Size = new Size(46, 22),
            Enabled = false,
            Text = "1"
        };
        txtCustom.TextChanged += (_, _) => OnCustomChanged();

        var btnRun = CreateBtn("Запустить выбранный", SystemColors.Control, SystemColors.ControlText);
        btnRun.Location = new Point(8, 38);
        btnRun.Size = new Size(130, 26);
        btnRun.Click += (_, _) => StartSelected();

        btnRename = CreateBtn("Переименовать", SystemColors.Control, SystemColors.ControlText);
        btnRename.Location = new Point(144, 38);
        btnRename.Size = new Size(95, 26);
        btnRename.Click += (_, _) => RenameSelected();

        btnDelete = CreateBtn("Удалить", SystemColors.Control, SystemColors.ControlText);
        btnDelete.Location = new Point(246, 38);
        btnDelete.Size = new Size(70, 26);
        btnDelete.Click += (_, _) => DeleteSelected();

        pnlSet.Controls.AddRange(new Control[] { lblSpeed, cmbSpeed, lblRepeats, cmbRepeats, txtCustom, btnRun, btnRename, btnDelete });
        Controls.Add(pnlSet);
        y += pnlSet.Height + gap;

        // --- Статус и прогресс ---
        lblStatus = new Label { Location = new Point(x, y), Size = new Size(w, 18), Text = "Готово" };
        Controls.Add(lblStatus);
        y += 20;

        lblEvents = new Label { Location = new Point(x, y), Size = new Size(w, 18), Text = "Событий: 0" };
        Controls.Add(lblEvents);
        y += 20;

        lblProgress = new Label { Location = new Point(x, y), Size = new Size(w, 18), Text = "Повторение: —" };
        Controls.Add(lblProgress);
        y += 22;

        lblHotkeys = new Label
        {
            Location = new Point(x, y),
            Size = new Size(w, 34),
            Text = "Горячие клавиши: Ctrl+Q — старт   Ctrl+Z — стоп",
            Font = new Font(Font.FontFamily, 8.5f, FontStyle.Italic),
            ForeColor = Color.Gray
        };
        Controls.Add(lblHotkeys);

        // Начальное состояние кнопок
        SetUiState(UiState.Idle);
    }

    private static Button CreateBtn(string text, Color back, Color fore)
    {
        var b = new Button { Text = text, BackColor = back, ForeColor = fore, FlatStyle = FlatStyle.Flat };
        b.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);
        return b;
    }

    // ---------- Запись ----------
    private void ToggleRecord()
    {
        if (_recorder.IsRecording)
        {
            StopRecording();
        }
        else
        {
            StartRecording();
        }
    }

    private void StartRecording()
    {
        if (_player.IsPlaying) return; // не пишем во время воспроизведения

        _editing = new Scenario { Name = "(Новый сценарий)" };
        _recorder.SetPlaying(false);
        try { _recorder.StartRecording(); }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось начать запись: {ex.Message}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _editing = null;
            return;
        }

        SetUiState(UiState.Recording);
        lblStatus.Text = "Запись…";
        lblEvents.Text = "Событий: 0";
    }

    private void StopRecording()
    {
        _recorder.StopRecording();
        lblStatus.Text = "Готово";

        if (_editing != null && _editing.Events.Count > 0)
        {
            var res = MessageBox.Show(
                $"Записано событий: {_editing.Events.Count}. Сохранить сценарий?",
                "ALClicker", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (res == DialogResult.Yes) PromptSaveNewScenario();
            else if (res == DialogResult.Cancel)
            {
                // оставить в памяти как несохранённый
                lblStatus.Text = "Запись остановлена (не сохранено)";
            }
        }

        _editing = null;
        SetUiState(UiState.Idle);
        RefreshScenarioList();
    }

    private void PromptSaveNewScenario()
    {
        var name = PromptInput("Название сценария", "Введите название:", _editing?.Name ?? "Новый сценарий");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();

        var scenario = _editing!;
        scenario.Name = name;
        scenario.Speed = ParseSpeed(cmbSpeed.Text);
        scenario.RepeatMode = ParseRepeatMode(cmbRepeats.Text, out var cnt);
        scenario.RepeatCount = cnt;
        scenario.CustomRepeatCount = ParseCustom();

        var (ok, err) = _scenarios.Save(scenario);
        if (!ok)
        {
            MessageBox.Show($"Не удалось сохранить: {err}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        RefreshScenarioList();
        SelectScenarioByName(name);
        lblStatus.Text = "Сохранено";
        MessageBox.Show($"Сценарий «{name}» сохранён.", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ---------- Воспроизведение ----------
    private void StartSelected()
    {
        if (_player.IsPlaying) return; // защита от второго запуска
        if (_recorder.IsRecording) return;
        if (_selected == null || _selected.Events.Count == 0)
        {
            MessageBox.Show("Выберите сценарий для воспроизведения.", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        // Применяем текущие настройки из UI к выбранному сценарию
        _selected.Speed = ParseSpeed(cmbSpeed.Text);
        _selected.RepeatMode = ParseRepeatMode(cmbRepeats.Text, out var cnt);
        _selected.RepeatCount = cnt;
        _selected.CustomRepeatCount = ParseCustom();

        SetUiState(UiState.Playing);
        _recorder.SetPlaying(true); // не записывать собственные события при воспроизведении

        var token = default(System.Threading.CancellationToken);
        _ = _player.PlayAsync(
            _selected.Events, _selected.Speed, _selected.RepeatMode, _selected.RepeatCount, token);
    }

    private void StopEverything()
    {
        if (_recorder.IsRecording) _recorder.StopRecording();
        _player.Stop();
        SetUiState(UiState.Idle);
        _recorder.SetPlaying(false);
        lblStatus.Text = "Остановлено";
    }

    private void OnPlaybackCompleted()
    {
        SetUiState(UiState.Idle);
        _recorder.SetPlaying(false);
        lblStatus.Text = "Воспроизведение завершено";
    }

    private void OnPlaybackStopped()
    {
        SetUiState(UiState.Idle);
        _recorder.SetPlaying(false);
        lblStatus.Text = "Остановлено пользователем";
    }

    // ---------- Горячие клавиши ----------
    private void OnHotkeyQ()
    {
        if (_recorder.IsRecording || _player.IsPlaying) return; // не запускать поверх текущего
        Invoke(new Action(() =>
        {
            if (_selected == null || _selected.Events.Count == 0) return;
            StartSelected();
        }));
    }

    private void OnHotkeyZ()
    {
        Invoke(new Action(() => StopEverything()));
    }

    // ---------- Список сценариев ----------
    private void RefreshScenarioList()
    {
        var names = _scenarios.ListScenarioNames();
        _suppressSelection = true;
        lstScenarios.Items.Clear();
        lstScenarios.Items.AddRange(names.Cast<object>().ToArray());
        _suppressSelection = false;
        if (lstScenarios.Items.Count > 0) lstScenarios.SelectedIndex = 0;
    }

    private void OnScenarioSelected()
    {
        if (_suppressSelection) return;
        var name = lstScenarios.SelectedItem as string;
        if (string.IsNullOrEmpty(name)) { _selected = null; return; }

        var (scenario, err) = _scenarios.Load(name);
        if (scenario == null)
        {
            MessageBox.Show($"Не удалось загрузить scénario: {err}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _selected = null;
            return;
        }

        _selected = scenario;
        FillSettingsFrom(scenario);
        lblEvents.Text = $"Событий: {scenario.Events.Count}";
        lblStatus.Text = $"Выбран: {scenario.Name}";
    }

    private void SelectScenarioByName(string name)
    {
        for (int i = 0; i < lstScenarios.Items.Count; i++)
        {
            if (lstScenarios.Items[i] as string == name)
            {
                _suppressSelection = true;
                lstScenarios.SelectedIndex = i;
                _suppressSelection = false;
                break;
            }
        }
    }

    // ---------- Настройки (скорость / повторы) ----------
    private void FillSettingsFrom(Scenario s)
    {
        _suppressSelection = true;
        cmbSpeed.SelectedItem = FormatSpeed(s.Speed);
        if (s.RepeatMode == RepeatMode.Infinite)
        {
            cmbRepeats.SelectedItem = "Бесконечно";
            txtCustom.Enabled = false;
        }
        else if (RepeatOptions.Presets.Contains(s.RepeatCount))
        {
            cmbRepeats.SelectedItem = s.RepeatCount.ToString();
            txtCustom.Enabled = false;
        }
        else
        {
            cmbRepeats.SelectedItem = "Произвольное…";
            txtCustom.Enabled = true;
            txtCustom.Text = s.CustomRepeatCount.ToString();
        }
        _suppressSelection = false;
    }

    private void OnSettingsChanged()
    {
        if (_suppressSelection || _selected == null) return;
        _selected.Speed = ParseSpeed(cmbSpeed.Text);
    }

    private void OnRepeatsChanged()
    {
        if (_suppressSelection || _selected == null) return;
        txtCustom.Enabled = cmbRepeats.Text == "Произвольное…";
        var mode = ParseRepeatMode(cmbRepeats.Text, out var cnt);
        _selected.RepeatMode = mode;
        _selected.RepeatCount = cnt;
        _selected.CustomRepeatCount = ParseCustom();
    }

    private void OnCustomChanged()
    {
        if (_suppressSelection || _selected == null) return;
        if (!int.TryParse(txtCustom.Text, out var n) || n < 1) n = 1;
        _selected.CustomRepeatCount = n;
        _selected.RepeatMode = RepeatMode.Finite;
        _selected.RepeatCount = n;
    }

    private void SaveSelected()
    {
        if (_selected == null) return;
        _selected.Speed = ParseSpeed(cmbSpeed.Text);
        _selected.RepeatMode = ParseRepeatMode(cmbRepeats.Text, out var cnt);
        _selected.RepeatCount = cnt;
        _selected.CustomRepeatCount = ParseCustom();

        var (ok, err) = _scenarios.Save(_selected);
        if (!ok) MessageBox.Show($"Ошибка сохранения: {err}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Error);
        else
        {
            RefreshScenarioList();
            SelectScenarioByName(_selected.Name);
            lblStatus.Text = "Сохранено";
            MessageBox.Show($"Сценарий «{_selected.Name}» сохранён.", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void NewScenario()
    {
        if (_player.IsPlaying) return;
        _editing = new Scenario { Name = "(Новый сценарий)" };
        lstScenarios.ClearSelected();
        _selected = null;
        lblEvents.Text = "Событий: 0";
        lblStatus.Text = "Новый сценарий готов к записи";
        SetUiState(UiState.Idle);
    }

    private void RenameSelected()
    {
        if (_selected == null) return;
        var newName = PromptInput("Переименование", "Новое название:", _selected.Name);
        if (string.IsNullOrWhiteSpace(newName)) return;
        newName = newName.Trim();

        var (ok, err) = _scenarios.Rename(_selected.Name, newName);
        if (!ok) { MessageBox.Show($"Ошибка: {err}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        _selected.Name = newName;
        RefreshScenarioList();
        SelectScenarioByName(newName);
        lblStatus.Text = "Переименовано";
    }

    private void DeleteSelected()
    {
        if (_selected == null) return;
        if (MessageBox.Show($"Удалить сценарий «{_selected.Name}»?", "ALClicker",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        var (ok, err) = _scenarios.Delete(_selected.Name);
        if (!ok) { MessageBox.Show($"Ошибка: {err}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        _selected = null;
        RefreshScenarioList();
        lblEvents.Text = "Событий: 0";
        lblStatus.Text = "Удалено";
    }

    // ---------- Вспомогательное ----------
    private static double ParseSpeed(string text) =>
        text switch
        {
            "1.0x" => 1.0,
            "1.2x" => 1.2,
            "1.5x" => 1.5,
            "1.8x" => 1.8,
            "2.0x" => 2.0,
            _ => 1.0
        };

    private static string FormatSpeed(double speed) =>
        speed switch
        {
            1.0 => "1.0x",
            1.2 => "1.2x",
            1.5 => "1.5x",
            1.8 => "1.8x",
            2.0 => "2.0x",
            _ => "1.0x"
        };

    private static RepeatMode ParseRepeatMode(string text, out int count)
    {
        if (text == "Бесконечно") { count = 1; return RepeatMode.Infinite; }
        if (text == "Произвольное…") { count = 1; return RepeatMode.Finite; }
        if (int.TryParse(text, out var n) && n >= 1) { count = n; return RepeatMode.Finite; }
        count = 1; return RepeatMode.Finite;
    }

    private int ParseCustom()
    {
        if (!int.TryParse(txtCustom.Text, out var n) || n < 1) n = 1;
        return n;
    }

    private void SetProgress(int current, int total)
    {
        if (total <= 0) lblProgress.Text = $"Повторение {current} — бесконечный режим";
        else lblProgress.Text = $"Повторение {current} из {total}";
    }

    private static string? PromptInput(string title, string prompt, string defaultValue)
    {
        var dlg = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            Size = new Size(360, 160)
        };
        var lbl = new Label { Location = new Point(12, 14), Size = new Size(320, 30), Text = prompt };
        var txt = new TextBox { Location = new Point(12, 46), Size = new Size(320, 24), Text = defaultValue };
        var btnOk = new Button { Text = "ОК", DialogResult = DialogResult.OK, Location = new Point(172, 86), Size = new Size(80, 28) };
        var btnCancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel, Location = new Point(260, 86), Size = new Size(80, 28) };
        dlg.AcceptButton = btnOk;
        dlg.CancelButton = btnCancel;
        dlg.Controls.AddRange(new Control[] { lbl, txt, btnOk, btnCancel });
        if (dlg.ShowDialog() == DialogResult.OK) return txt.Text;
        return null;
    }

    // Recorder events
    private void OnRecorderEventRecorded(ClickEvent evt)
    {
        Invoke(new Action(() =>
        {
            lblEvents.Text = $"Событий: {_recorder.EventCount}";
            _editing?.Events.Add(evt);
        }));
    }

    private void OnRecorderLimitReached(int count)
    {
        Invoke(new Action(() =>
        {
            MessageBox.Show($"Достигнут лимит {count} событий. Запись остановлена. Сохраните сценарий.", "ALClicker",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            StopRecording();
        }));
    }

    private void OnRecorderStateChanged(bool isRecording)
    {
        btnRecord.Text = isRecording ? "● Запись… (стоп)" : "● Записать новый";
        btnRecord.BackColor = isRecording ? Color.FromArgb(120, 0, 0) : Color.FromArgb(192, 0, 0);
    }

    // ---------- Состояние UI ----------
    private enum UiState { Idle, Recording, Playing }

    private void SetUiState(UiState state)
    {
        bool recording = state == UiState.Recording;
        bool playing = state == UiState.Playing;

        btnRecord.Enabled = !playing;
        btnStart.Enabled = !playing && !recording && _selected != null && _selected.Events.Count > 0;
        btnStop.Enabled = recording || playing;
        lstScenarios.Enabled = !recording && !playing;
        cmbSpeed.Enabled = !playing;
        cmbRepeats.Enabled = !playing;
        txtCustom.Enabled = !playing && cmbRepeats.Text == "Произвольное…";
        btnNew.Enabled = !playing && !recording;
        btnSave.Enabled = !playing && !recording && _selected != null;
        btnRename.Enabled = !playing && !recording && _selected != null;
        btnDelete.Enabled = !playing && !recording && _selected != null;
    }
}
