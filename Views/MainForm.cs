using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ALClicker.Models;
using ALClicker.Services;

namespace ALClicker.Views;

/// <summary>
/// Компактное плавающее окно управления ALClicker.
/// Изменяемое sized окно со стандартными системными кнопками (свернуть / закрыть).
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
    private Button btnMinimize;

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
    private Scenario? _editing;      // сценарий, который сейчас записывается (ещё не опубликован)
    private Scenario? _selected;     // выбранный в списке scenario
    private bool _suppressSelection;

    public MainForm()
    {
        _hotkeys = new HotkeyManager(this.Handle);

        Text = "ALClicker";
        // Sizable: стандартная заголовковая панель Windows со системными кнопками
        // «—» (минимизация на панель задач) и «X» (закрытие). Окно изменяемого
        // размера из любого края и угла. Сворачивание не останавливает запись
        // и воспроизведение; клик по значку на панели задач восстанавливает окно.
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = true;
        ControlBox = true;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(50, 50);
        Size = new Size(520, 500);
        MinimumSize = new Size(400, 360);
        TopMost = true;

        BuildUi();

        // Регистрация горячих клавиш
        bool hotkeysOk = _hotkeys.Register();
        _hotkeys.HotkeyQ += OnHotkeyQ;
        _hotkeys.HotkeyZ += OnHotkeyZ;

        // recorder events
        // Не записывать собственные клики по интерфейсу ALClicker
        _recorder.SetOwnerWindow(this.Handle);

        _recorder.EventRecorded += OnRecorderEventRecorded;
        _recorder.StateChanged += OnRecorderStateChanged;

        // player events (marshal to UI thread)
        _player.RepeatProgress += (cur, total) =>
            Invoke(new Action(() => SetProgress(cur, total)));
        _player.StatusChanged += s => Invoke(new Action(() => { lblStatus.Text = s; }));
        _player.Completed += () => Invoke(new Action(OnPlaybackCompleted));
        _player.Stopped += () => Invoke(new Action(OnPlaybackStopped));

        RefreshScenarioList();
        DiagnosticLogger.Log("App", $"MainForm инициализирован. ScenariosDir={_scenarios.ScenariosDir}, сохранено={_scenarios.SavedCount}, лимит={ScenarioManager.MaxScenarios}");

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
            if (res == DialogResult.Yes)
            {
                if (!PromptSaveNewScenario())
                {
                    // Пользователь отменил ввод названия или сохранение не удалось — не закрываем.
                    e.Cancel = true;
                    return;
                }
            }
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

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        DiagnosticLogger.Log("Window", $"Размер окна изменён: {Size}");
    }

    // ---------- Построение интерфейса ----------
    private void BuildUi()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(5) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        Controls.Add(layout);

        int r = 0;
        void AddRow(Control c, bool grow = false)
        {
            layout.RowStyles.Add(grow
                ? new RowStyle(SizeType.Percent, 30F)
                : new RowStyle(SizeType.AutoSize));
            c.Anchor = grow
                ? AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom
                : AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            layout.Controls.Add(c, 0, r);
            r++;
        }

        // --- Верхняя панель: основные кнопки ---
        var pnlTop = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoScroll = false,
            Margin = new Padding(0)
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

        // Заметная кнопка минимизации внутри панели приложения.
        // Выполняет реальное свёртывание окна (WindowState = Minimized),
        // запись и воспроизведение при этом продолжаются.
        btnMinimize = CreateBtn("—", SystemColors.Control, SystemColors.ControlText);
        btnMinimize.Width = 45;
        btnMinimize.Click += (_, _) => WindowState = FormWindowState.Minimized;

        pnlTop.Controls.AddRange(new Control[] { btnRecord, btnStart, btnStop, btnNew, btnSave, btnMinimize });
        AddRow(pnlTop);

        // --- Always on Top ---
        chkTopMost = new CheckBox
        {
            Text = "Поверх всех окон",
            Checked = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
        };
        chkTopMost.CheckedChanged += (_, _) => TopMost = chkTopMost.Checked;
        AddRow(chkTopMost);

        // --- Список сценариев (счётчик событий ближе к списку) ---
        var pnlListHeader = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
        };
        pnlListHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pnlListHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var lblList = new Label { Text = "Сохранённые сценарии:", Anchor = AnchorStyles.Left | AnchorStyles.Top };
        lblEvents = new Label { Text = "Событий: 0", Anchor = AnchorStyles.Right | AnchorStyles.Top, AutoEllipsis = true };
        pnlListHeader.Controls.Add(lblList, 0, 0);
        pnlListHeader.Controls.Add(lblEvents, 1, 0);
        AddRow(pnlListHeader);

        lstScenarios = new ListBox
        {
            Sorted = false,
            IntegralHeight = false,
        };
        lstScenarios.SelectedIndexChanged += (_, _) => OnScenarioSelected();
        AddRow(lstScenarios, grow: true);

        // --- Настройки выбранного сценария ---
        var pnlSet = new TableLayoutPanel
        {
            ColumnCount = 4,
            RowCount = 3,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
            Padding = new Padding(7),
        };
        pnlSet.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));   // метка
        pnlSet.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F)); // комбобокс скорости
        pnlSet.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));   // метка / текстбокс повтора
        pnlSet.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F)); // комбобокс повторов

        var lblSpeed = new Label { Text = "Скорость:", Anchor = AnchorStyles.Left | AnchorStyles.Top };
        cmbSpeed = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
        };
        cmbSpeed.Items.AddRange(new object[] { "1.0x", "1.2x", "1.5x", "1.8x", "2.0x", "3.0x", "4.0x", "5.0x" });
        cmbSpeed.SelectedIndex = 0;
        cmbSpeed.SelectedIndexChanged += (_, _) => OnSettingsChanged();

        var lblRepeats = new Label { Text = "Повторы:", Anchor = AnchorStyles.Left | AnchorStyles.Top };
        cmbRepeats = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
        };
        cmbRepeats.Items.AddRange(RepeatOptions.Presets.Select(p => (object)p.ToString()).Concat(new object[] { "Произвольное…", "Бесконечно" }).ToArray());
        cmbRepeats.SelectedIndex = 0;
        cmbRepeats.SelectedIndexChanged += (_, _) => OnRepeatsChanged();

        txtCustom = new TextBox
        {
            Text = "1",
            Enabled = false,
            Width = 55,
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
        };
        txtCustom.TextChanged += (_, _) => OnCustomChanged();

        var btnRun = CreateBtn("Запустить выбранный", SystemColors.Control, SystemColors.ControlText);
        btnRun.Click += (_, _) => StartSelected();

        btnRename = CreateBtn("Переименовать", SystemColors.Control, SystemColors.ControlText);
        btnRename.Click += (_, _) => RenameSelected();

        btnDelete = CreateBtn("Удалить", SystemColors.Control, SystemColors.ControlText);
        btnDelete.Click += (_, _) => DeleteSelected();

        var pnlButtons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
            Margin = new Padding(0)
        };
        pnlButtons.Controls.AddRange(new Control[] { btnRun, btnRename, btnDelete });

        pnlSet.Controls.Add(lblSpeed, 0, 0);
        pnlSet.SetColumnSpan(cmbSpeed, 3);
        pnlSet.Controls.Add(cmbSpeed, 1, 0);
        pnlSet.Controls.Add(lblRepeats, 0, 1);
        pnlSet.Controls.Add(cmbRepeats, 1, 1);
        pnlSet.Controls.Add(txtCustom, 2, 1);
        pnlSet.SetColumnSpan(pnlButtons, 4);
        pnlSet.Controls.Add(pnlButtons, 0, 2);
        AddRow(pnlSet);

        // --- Статус и прогресс ---
        var pnlStatus = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
        };
        pnlStatus.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        pnlStatus.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));

        lblStatus = new Label { Text = "Готово", Anchor = AnchorStyles.Left | AnchorStyles.Top, AutoEllipsis = true };
        lblProgress = new Label { Text = "Повторение: —", Anchor = AnchorStyles.Left | AnchorStyles.Top, AutoEllipsis = true };
        pnlStatus.Controls.Add(lblStatus, 0, 0);
        pnlStatus.Controls.Add(lblProgress, 1, 0);
        AddRow(pnlStatus);

        lblHotkeys = new Label
        {
            Text = "Горячие клавиши: Ctrl+Q — старт   Ctrl+Z — стоп",
            Font = new Font(Font.FontFamily, 8.5f, FontStyle.Italic),
            ForeColor = Color.Gray,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
            AutoEllipsis = true,
        };
        AddRow(lblHotkeys);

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

        // Ограничение количества сохранённых сценариев: не начинать новую запись,
        // если scenarios уже на лимите и нет активного несохранённого черновика.
        if (!_recorder.IsRecording)
        {
            var savedCount = _scenarios.ListScenarioNames().Count;
            if (savedCount >= ScenarioManager.MaxScenarios && (_editing == null || _editing.Events.Count == 0))
            {
                MessageBox.Show(
                    $"Достигнут лимит: {ScenarioManager.MaxScenarios} сценариев. Удалите один из существующих перед созданием нового.",
                    "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }

        _editing = new Scenario { Name = "(Новый сценарий)" };
        DiagnosticLogger.Log("Record", $"Создан черновик _editing (Id={_editing.Id}, Name={_editing.Name}, события={_editing.Events.Count})");
        _recorder.SetPlaying(false);
        try { _recorder.StartRecording(); }
        catch (Exception ex)
        {
            DiagnosticLogger.Log("Record", $"Ошибка запуска записи: {ex.Message}");
            MessageBox.Show($"Не удалось начать запись: {ex.Message}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _editing = null;
            return;
        }
        DiagnosticLogger.Log("Record", "Запись запущена (_recorder.StartRecording выполнен)");

        SetUiState(UiState.Recording);
        lblStatus.Text = "Запись…";
        lblEvents.Text = "Событий: 0";
    }

    private void StopRecording()
    {
        var eventCount = _editing?.Events.Count ?? 0;
        _recorder.StopRecording();
        DiagnosticLogger.Log("Record", $"Запись остановлена. _editing={(_editing != null ? "есть" : "нет")}, события в черновике={eventCount}");
        lblStatus.Text = "Готово";

        if (_editing != null && _editing.Events.Count > 0)
        {
            var res = MessageBox.Show(
                $"Записано событий: {_editing.Events.Count}. Сохранить сценарий?",
                "ALClicker", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            DiagnosticLogger.Log("Record", $"Диалог сохранения после остановки: {res}");

            if (res == DialogResult.Yes)
            {
                if (PromptSaveNewScenario())
                {
                    _editing = null; // черновик опубликован как полноценный сценарий
                    DiagnosticLogger.Log("Record", "_editing очищен после успешного сохранения");
                }
                else
                {
                    // Имя не введено или ошибка сохранения — черновик остаётся в памяти
                    DiagnosticLogger.Log("Record", "Сохранение не завершено, _editing оставлен в памяти");
                }
            }
            else if (res == DialogResult.No)
            {
                _editing = null; // пользователь явно отказался от сохранения
                DiagnosticLogger.Log("Record", "_editing отклонён пользователем (No) и очищен");
            }
            else if (res == DialogResult.Cancel)
            {
                // оставить в памяти как несохранённый — можно сохранить позже через «Сохранить»
                lblStatus.Text = "Запись остановлена (не сохранено)";
                DiagnosticLogger.Log("Record", "_editing оставлен в памяти (Cancel), не сохранён");
            }
        }

        SetUiState(UiState.Idle);
        RefreshScenarioList();
    }

    /// <summary>
    /// Сохранить текущий черновик _editing под введённым пользователем названием.
    /// Название делается уникальным (при совпадении добавляется номер), старый файл
    /// никогда не перезаписывается автоматически. Возвращает true при успехе.
    /// </summary>
    private bool PromptSaveNewScenario()
    {
        if (_editing == null)
        {
            DiagnosticLogger.Log("Save", "PromptSaveNewScenario: _editing == null, нечего сохранять");
            return false;
        }

        var name = PromptInput("Название сценария", "Введите название:", _editing.Name ?? "Новый сценарий");
        if (string.IsNullOrWhiteSpace(name))
        {
            DiagnosticLogger.Log("Save", "PromptSaveNewScenario: пользователь отменил ввод названия");
            return false;
        }
        name = name.Trim();

        // Делаем название уникальным, чтобы не перезаписать существующий сценарий.
        var baseName = name;
        int suffix = 1;
        while (_scenarios.Exists(name))
        {
            name = $"{baseName} ({suffix})";
            suffix++;
        }
        if (name != baseName)
        {
            DiagnosticLogger.Log("Save", $"PromptSaveNewScenario: название скорректировано для уникальности: \"{baseName}\" → \"{name}\"");
            MessageBox.Show($"Сценарий с названием «{baseName}» уже существует. Сохранено как «{name}».",
                "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Лимит на новое scenario: нельзя создать (21-е), если scenarios на лимите.
        var isNew = !_scenarios.Exists(name);
        if (isNew && _scenarios.SavedCount >= ScenarioManager.MaxScenarios)
        {
            MessageBox.Show(
                $"Достигнут лимит: {ScenarioManager.MaxScenarios} сценариев. Удалите один из существующих.",
                "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        _editing.Name = name;
        ApplyUiSettings(_editing);

        DiagnosticLogger.Log("Save", $"PromptSaveNewScenario: имя=\"{name}\", Id={_editing.Id}, события={_editing.Events.Count}, скорость={_editing.Speed}, повторы={_editing.RepeatMode}={_editing.RepeatCount}");
        var (ok, err) = _scenarios.Save(_editing);
        if (!ok)
        {
            DiagnosticLogger.Log("Save", $"PromptSaveNewScenario: ScenarioManager.Save вернул неудачу: {err}");
            MessageBox.Show($"Не удалось сохранить: {err}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        RefreshScenarioList();
        SelectScenarioByName(name);
        lblStatus.Text = "Сохранено";
        MessageBox.Show($"Сценарий «{name}» сохранён.", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
        DiagnosticLogger.Log("Save", $"PromptSaveNewScenario: сценарий \"{name}\" сохранён, список обновлён и сценарий выбран");
        return true;
    }

    /// <summary>
    /// Применить текущие настройки из UI к сценарию (скорость, режим и количество повторений).
    /// </summary>
    private void ApplyUiSettings(Scenario s)
    {
        s.Speed = ParseSpeed(cmbSpeed.Text);
        s.RepeatMode = ParseRepeatMode(cmbRepeats.Text, out var cnt);
        s.RepeatCount = cnt;
        s.CustomRepeatCount = ParseCustom();
    }

    /// <summary>
    /// Сохранить scénario, обновить список сценариев и выделить его в списке.
    /// Возвращает true при успешном сохранении. Используется для редактирования
    /// уже существующего (выбранного) сценария — явное действие пользователя.
    /// </summary>
    private bool SaveScenario(Scenario s)
    {
        if (s == null) return false;
        ApplyUiSettings(s);

        // Редактирование существующего сценария: перезапись файла только
        // с явного подтверждения пользователя (явная операция сохранения).
        if (_scenarios.Exists(s.Name))
        {
            var confirm = MessageBox.Show(
                $"Сценарий «{s.Name}» уже существует. Перезаписать его?",
                "ALClicker", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);
            if (confirm != DialogResult.Yes)
            {
                DiagnosticLogger.Log("Save", $"SaveScenario: пользователь отменил перезапись «{s.Name}»");
                return false;
            }
        }

        DiagnosticLogger.Log("Save", $"SaveScenario: имя=\"{s.Name}\", Id={s.Id}, события={s.Events.Count}");
        var (ok, err) = _scenarios.Save(s);
        if (!ok)
        {
            DiagnosticLogger.Log("Save", $"SaveScenario: ScenarioManager.Save вернул неудачу: {err}");
            MessageBox.Show($"Ошибка сохранения: {err}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        RefreshScenarioList();
        SelectScenarioByName(s.Name);
        lblStatus.Text = "Сохранено";
        MessageBox.Show($"Сценарий «{s.Name}» сохранён.", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
        DiagnosticLogger.Log("Save", $"SaveScenario: сценарий \"{s.Name}\" сохранён, список обновлён и сценарий выбран");
        return true;
    }

    private void SaveSelected()
    {
        // Неопубликованный черновик записи сохраняется только через ввод названия
        // (PromptSaveNewScenario), чтобы никогда не перезаписать старый файл.
        if (_editing != null && _editing.Events.Count > 0)
        {
            PromptSaveNewScenario();
            return;
        }
        if (_selected == null) return;
        SaveScenario(_selected);
    }

    // ---------- Воспроизведение ----------
    private void StartSelected()
    {
        if (_player.IsPlaying) return; // защита от второго запуска
        if (_recorder.IsRecording) return;
        if (_selected == null || _selected.Events.Count == 0)
        {
            MessageBox.Show("Выберите scénario для воспроизведения.", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        // Применяем текущие настройки из UI к выбранному scénario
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
        if (_recorder.IsRecording)
        {
            // Идём через StopRecording, чтобы запись не выбрасывалась молча:
            // пользователю будет предложено сохранить scénario.
            StopRecording();
            return;
        }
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
        DiagnosticLogger.Log("Storage", $"RefreshScenarioList: найдено scénario={names.Count}");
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
            DiagnosticLogger.Log("Storage", $"OnScenarioSelected: загрузку \"{name}\" не удалось: {err}");
            MessageBox.Show($"Не удалось загрузить scénario: {err}", "ALClicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _selected = null;
            return;
        }

        _selected = scenario;
        FillSettingsFrom(scenario);
        lblEvents.Text = $"Событий: {scenario.Events.Count}";
        lblStatus.Text = $"Выбран: {scenario.Name}";
        DiagnosticLogger.Log("Storage", $"OnScenarioSelected: scénario \"{scenario.Name}\" загружен, события={scenario.Events.Count}");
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

    private void NewScenario()
    {
        if (_player.IsPlaying) return;
        if (_editing != null && _editing.Events.Count > 0)
            DiagnosticLogger.Log("Record", "NewScenario: создан новый черновик, предыдущий несохранённый _editing заменяется");
        _editing = new Scenario { Name = "(Новый сценарий)" };
        DiagnosticLogger.Log("Record", "NewScenario: создан пустой черновик сценария");
        lstScenarios.ClearSelected();
        _selected = null;
        lblEvents.Text = "Событий: 0";
        lblStatus.Text = "Новый scénario готов к записи";
        SetUiState(UiState.Idle);
    }

    private void RenameSelected()
    {
        if (_selected == null) return;
        var newName = PromptInput("Переименование", "Новое название:", _selected.Name);
        if (string.IsNullOrWhiteSpace(newName)) return;
        newName = newName.Trim();

        // Переименование существующего scénario — требует подтверждения на перезапись,
        // если файл с таким названием уже существует (обрабатывается в ScenarioManager.Rename).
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
        if (MessageBox.Show($"Удалить scénario «{_selected.Name}»?", "ALClicker",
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
            "3.0x" => 3.0,
            "4.0x" => 4.0,
            "5.0x" => 5.0,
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
            3.0 => "3.0x",
            4.0 => "4.0x",
            5.0 => "5.0x",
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
            DiagnosticLogger.Log("Record", $"Событие #{_recorder.EventCount} type={evt.Type} X={evt.X} Y={evt.Y}, в _editing.Events теперь={_editing?.Events.Count ?? 0}");
        }));
    }

    private void OnRecorderStateChanged(bool isRecording)
    {
        btnRecord.Text = isRecording ? "● Запись… (стоп)" : "● Записать новый";
        btnRecord.BackColor = isRecording ? Color.FromArgb(120, 0, 0) : Color.FromArgb(192, 0, 0);
        DiagnosticLogger.Log("Record", $"Состояние записи изменилось: isRecording={isRecording}");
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
        btnSave.Enabled = !playing && !recording && (_selected != null || (_editing != null && _editing.Events.Count > 0));
        btnRename.Enabled = !playing && !recording && _selected != null;
        btnDelete.Enabled = !playing && !recording && _selected != null;
    }
}
