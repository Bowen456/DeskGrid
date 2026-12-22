using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DeskOrganizer
{
    public static class ArchiveEntryPoint
    {
        // This signature is the contract for ICLRRuntimeHost::ExecuteInDefaultAppDomain.
        public static int Run(string arguments)
        {
            var serializer = new DataContractJsonSerializer(typeof(string[]));
            string[] paths;
            using (var input = new MemoryStream(Encoding.UTF8.GetBytes(arguments)))
                paths = (string[])serializer.ReadObject(input);

            int result = 0;
            var ui = new Thread(delegate()
            {
                try { Program.Run(paths); }
                catch (Exception error)
                {
                    result = 1;
                    MessageBox.Show(error.Message, ArchiveWindow.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            });
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            ui.Join();
            return result;
        }
    }

    internal static class Program
    {
        internal static void Run(string[] args)
        {
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskOrganizer", "Archive");
            using (var lease = new Mutex(false, @"Local\DeskOrganizer.Archive.01"))
            {
                bool owned = false;
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    try { owned = lease.WaitOne(attempt == 0 ? 0 : 125); }
                    catch (AbandonedMutexException) { owned = true; }
                    if (owned || ArchiveWindow.ActivateExisting(args)) break;
                }
                if (!owned) return;
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new ArchiveWindow(new ArchiveEngine(data), args.Length == 0 ? null : args));
                }
                finally { lease.ReleaseMutex(); }
            }
        }
    }

    internal sealed class ArchiveWindow : Form
    {
        internal const string WindowTitle = "文件归档 · 桌面格";
        private static readonly Color Surface = Color.FromArgb(249, 251, 251);
        private static readonly Color Sidebar = Color.FromArgb(239, 245, 244);
        private static readonly Color Ink = Color.FromArgb(18, 41, 46);
        private static readonly Color Muted = Color.FromArgb(77, 99, 103);
        private readonly ArchiveEngine engine;
        private string[] selection;
        private readonly TextBox source = new TextBox();
        private readonly TextBox destination = new TextBox();
        private readonly Label summary = new Label();
        private readonly Label rulesStatus = new Label();
        private readonly Label historyStatus = new Label();
        private readonly DataGridView preview = Grid();
        private readonly DataGridView ruleGrid = Grid();
        private readonly DataGridView batches = Grid();
        private readonly DataGridView batchFiles = Grid();
        private readonly Panel views = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        private readonly Label pageTitle = TextLabel("", false);
        private readonly Label pageDescription = TextLabel("", true);
        private readonly Control[] sections;
        private readonly ArchiveButton[] navigation = new ArchiveButton[3];
        private readonly FlowLayoutPanel navPanel = new FlowLayoutPanel();
        private readonly Button move = ActionButton("移动选中文件", true);
        private readonly Button undo = ActionButton("撤销所选批次", true);
        private readonly BindingList<ArchiveRule> rules;
        private bool busy;

        public ArchiveWindow(ArchiveEngine engine, string[] selection)
        {
            this.engine = engine;
            this.selection = selection;
            ArchiveSettings settings = engine.LoadSettings();
            rules = new BindingList<ArchiveRule>(settings.Rules);

            Text = WindowTitle;
            Font = new Font("Microsoft YaHei UI", 9.5F);
            ForeColor = Ink;
            BackColor = Surface;
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(1200, 730);
            MinimumSize = new Size(950, 590);
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            var root = Stack(2);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(root);
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.Controls.Add(BuildNavigation(), 0, 0);
            var workspace = Stack(1);
            workspace.Padding = new Padding(30, 25, 30, 24);
            workspace.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            workspace.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            pageTitle.Font = new Font(Font.FontFamily, 23F, FontStyle.Bold);
            pageTitle.Margin = new Padding(0, 0, 0, 4);
            pageDescription.Margin = new Padding(1, 0, 0, 24);
            workspace.Controls.Add(pageTitle, 0, 0);
            workspace.Controls.Add(pageDescription, 0, 1);
            workspace.Controls.Add(views, 0, 2);
            root.Controls.Add(workspace, 1, 0);
            sections = new Control[] { BuildPreview(), BuildRules(), BuildHistory() };
            foreach (Control section in sections) views.Controls.Add(section);
            ShowSection(0);
            source.Text = selection == null ? settings.Source : "桌面格中选中的 " + selection.Length + " 个项目";
            destination.Text = settings.Destination;
            source.ReadOnly = selection != null;
            source.TextChanged += delegate { InvalidatePlan(); };
            destination.TextChanged += delegate { InvalidatePlan(); };
            rules.ListChanged += delegate { InvalidatePlan(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (busy && e.CloseReason == CloseReason.UserClosing)
                    e.Cancel = true;
            };
            InvalidatePlan();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int caption = ColorTranslator.ToWin32(Sidebar);
            int text = ColorTranslator.ToWin32(Ink);
            DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
            DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));
        }

        private Control BuildNavigation()
        {
            var side = Stack(1);
            side.BackColor = Sidebar;
            side.Padding = new Padding(17, 26, 17, 18);
            side.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            side.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            var brand = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(3, 0, 0, 28), WrapContents = false };
            var mark = new ArchiveMark { Size = new Size(34, 34), Margin = new Padding(0, 0, 10, 0) };
            var name = TextLabel("桌面格", false);
            name.Font = new Font(Font.FontFamily, 13F, FontStyle.Bold);
            name.Margin = new Padding(0, 5, 0, 0);
            brand.Controls.AddRange(new Control[] { mark, name });
            side.Controls.Add(brand, 0, 0);

            navPanel.Dock = DockStyle.Fill;
            navPanel.Margin = Padding.Empty;
            navPanel.FlowDirection = FlowDirection.TopDown;
            navPanel.WrapContents = false;
            string[] titles = { "预览与归档", "归档规则", "操作记录" };
            string[] icons = { "\uE8B7", "\uE71C", "\uE81C" };
            for (int index = 0; index < titles.Length; index++)
            {
                int section = index;
                var button = new ArchiveButton { Text = titles[index], Symbol = icons[index], Navigation = true, Size = new Size(174, 44), Margin = new Padding(0, 0, 0, 5) };
                button.Click += async delegate
                {
                    if (busy) return;
                    ShowSection(section);
                    if (section == 2) await RefreshHistory();
                };
                navigation[index] = button;
                navPanel.Controls.Add(button);
            }
            side.Controls.Add(navPanel, 0, 1);
            return side;
        }

        private void ShowSection(int section)
        {
            string[] titles = { "文件归档", "归档规则", "操作记录" };
            string[] descriptions = { "选择来源和目标文件夹，再核对每个文件的去向。", "按顺序匹配文件，采用第一条符合条件的规则。", "查看归档结果，或把文件移回原位置。" };
            pageTitle.Text = titles[section];
            pageDescription.Text = descriptions[section];
            for (int index = 0; index < sections.Length; index++)
            {
                sections[index].Visible = index == section;
                navigation[index].Selected = index == section;
                navigation[index].Invalidate();
            }
            sections[section].BringToFront();
        }

        private const int CopyData = 0x4A;
        private const int ArchiveSelection = 0x44534B;

        [StructLayout(LayoutKind.Sequential)]
        private struct SelectionMessage
        {
            public IntPtr Type;
            public int Bytes;
            public IntPtr Text;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string windowClass, string caption);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr sender,
            ref SelectionMessage data, uint flags, uint timeout, out IntPtr response);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern bool SetThreadPriority(IntPtr thread, int priority);

        internal static bool ActivateExisting(string[] files)
        {
            IntPtr window = FindWindow(null, WindowTitle);
            if (window == IntPtr.Zero) return false;
            ShowWindow(window, 9);
            SetForegroundWindow(window);
            if (files.Length != 0)
            {
                string text = String.Join("\0", files);
                IntPtr memory = Marshal.StringToHGlobalUni(text);
                try
                {
                    var data = new SelectionMessage { Type = new IntPtr(ArchiveSelection), Bytes = text.Length * 2, Text = memory };
                    IntPtr response;
                    SendMessageTimeout(window, CopyData, IntPtr.Zero, ref data, 2, 1200, out response);
                }
                finally { Marshal.FreeHGlobal(memory); }
            }
            return true;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == CopyData && message.LParam != IntPtr.Zero)
            {
                var data = (SelectionMessage)Marshal.PtrToStructure(message.LParam, typeof(SelectionMessage));
                if (!busy && data.Type.ToInt64() == ArchiveSelection && data.Bytes > 0 && data.Bytes <= 65534 && data.Bytes % 2 == 0)
                {
                    selection = Marshal.PtrToStringUni(data.Text, data.Bytes / 2).Split('\0');
                    source.ReadOnly = true;
                    source.Text = "桌面格中选中的 " + selection.Length + " 个项目";
                    ShowSection(0);
                    InvalidatePlan();
                    message.Result = new IntPtr(1);
                    return;
                }
            }
            base.WndProc(ref message);
        }

        private Control BuildPreview()
        {
            var layout = PageLayout(3);
            var paths = Stack(3);
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            AddPath(paths, 0, "来源文件夹", source, true);
            AddPath(paths, 1, "归档到", destination, false);
            layout.Controls.Add(paths, 0, 0);
            preview.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Pick", HeaderText = "选择", Width = 64 });
            preview.Columns.Add(ViewColumn("文件名", 23));
            preview.Columns.Add(ViewColumn("原文件夹", 29));
            preview.Columns.Add(ViewColumn("目标文件夹", 32));
            preview.Columns.Add(ViewColumn("状态", 16));
            preview.CurrentCellDirtyStateChanged += delegate
            {
                if (preview.IsCurrentCellDirty)
                    preview.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            preview.CellValueChanged += delegate { UpdateMoveButton(); };
            layout.Controls.Add(preview, 0, 1);

            var actions = Actions();
            var scan = ActionButton("预览归档");
            var toggle = ActionButton("全选 / 清空");
            scan.Click += async delegate { await RunPreview(); };
            toggle.Click += delegate
            {
                var available = preview.Rows.Cast<DataGridViewRow>().Where(row => !row.Cells[0].ReadOnly).ToArray();
                bool select = available.Any(row => !Equals(row.Cells[0].Value, true));
                foreach (var row in available)
                    row.Cells[0].Value = select;
            };
            move.Click += async delegate { await MoveSelection(); };
            ConfigureStatus(summary);
            actions.Controls.AddRange(new Control[] { scan, toggle, move, summary });
            layout.Controls.Add(actions, 0, 2);
            return layout;
        }

        private void AddPath(TableLayoutPanel paths, int row, string caption, TextBox box, bool pickSource)
        {
            var label = TextLabel(caption, false);
            label.Anchor = AnchorStyles.Left;
            label.Margin = new Padding(0, 0, 12, 0);
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Color.White;
            box.ForeColor = Ink;
            box.Dock = DockStyle.Top;
            var field = new ArchiveField { Dock = DockStyle.Fill, Height = 38, Margin = new Padding(0, 0, 9, 8) };
            field.Controls.Add(box);
            var browse = ActionButton("选择文件夹");
            browse.Margin = new Padding(0, 0, 0, 8);
            browse.Click += delegate
            {
                string chosen;
                try { chosen = FolderPicker.Choose(Handle, caption, box.Text); }
                catch (COMException error)
                {
                    MessageBox.Show(this, error.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                if (chosen == null) return;
                if (pickSource)
                {
                    selection = null;
                    box.ReadOnly = false;
                }
                box.Text = chosen;
            };
            paths.Controls.Add(label, 0, row);
            paths.Controls.Add(field, 1, row);
            paths.Controls.Add(browse, 2, row);
        }

        private Control BuildRules()
        {
            var layout = PageLayout(3);
            layout.Controls.Add(TextLabel("用分号隔开多个文件名通配符，例如 *.jpg;*.png。", true), 0, 0);
            ruleGrid.AutoGenerateColumns = false;
            ruleGrid.EditMode = DataGridViewEditMode.EditOnEnter;
            ruleGrid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "启用", DataPropertyName = "Enabled", Width = 56 });
            AddRuleColumn("文件名通配符", "Pattern", 38);
            AddRuleColumn("名称包含（可空）", "Contains", 24);
            AddRuleColumn("至少多少天未修改", "MinimumAge", 18);
            AddRuleColumn("目标子文件夹", "Folder", 24);
            ruleGrid.DataSource = rules;
            ruleGrid.DataError += delegate(object sender, DataGridViewDataErrorEventArgs e)
            {
                e.ThrowException = false;
                e.Cancel = true;
                rulesStatus.Text = "请输入有效的整数。";
            };
            layout.Controls.Add(ruleGrid, 0, 1);
            var actions = Actions();
            var add = ActionButton("新增规则");
            var remove = ActionButton("移除所选规则");
            var up = ActionButton("上移");
            var down = ActionButton("下移");
            var save = ActionButton("保存规则", true);
            add.Click += delegate
            {
                if (!ruleGrid.EndEdit()) return;
                rules.Add(new ArchiveRule { Enabled = true, Pattern = "*.ext", Folder = "新分类" });
                SelectRule(rules.Count - 1);
            };
            remove.Click += delegate
            {
                if (ruleGrid.EndEdit() && ruleGrid.CurrentRow != null)
                    rules.RemoveAt(ruleGrid.CurrentRow.Index);
            };
            up.Click += delegate { ReorderRule(-1); };
            down.Click += delegate { ReorderRule(1); };
            save.Click += async delegate
            {
                if (!ruleGrid.EndEdit()) return;
                ArchiveSettings settings = Settings();
                await Work(delegate { engine.SaveSettings(settings); return true; }, delegate { rulesStatus.Text = "规则已保存。"; }, rulesStatus);
            };
            ConfigureStatus(rulesStatus);
            actions.Controls.AddRange(new Control[] { add, remove, up, down, save, rulesStatus });
            layout.Controls.Add(actions, 0, 2);
            return layout;
        }

        private void AddRuleColumn(string caption, string property, float weight)
        {
            var column = ViewColumn(caption, weight);
            column.ReadOnly = false;
            column.DataPropertyName = property;
            ruleGrid.Columns.Add(column);
        }

        private void SelectRule(int index)
        {
            ruleGrid.ClearSelection();
            ruleGrid.CurrentCell = ruleGrid.Rows[index].Cells[1];
            ruleGrid.Rows[index].Selected = true;
        }

        private void ReorderRule(int direction)
        {
            if (!ruleGrid.EndEdit() || ruleGrid.CurrentRow == null)
                return;
            int before = ruleGrid.CurrentRow.Index;
            int after = before + direction;
            if (after < 0 || after >= rules.Count)
                return;
            ArchiveRule rule = rules[before];
            rules.RemoveAt(before);
            rules.Insert(after, rule);
            SelectRule(after);
        }

        private Control BuildHistory()
        {
            var layout = PageLayout(3);
            layout.Controls.Add(TextLabel("撤销会把仍可恢复的文件移回原路径。若原路径被占用或文件已修改，将提示具体原因。", true), 0, 0);
            var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            split.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
            split.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
            batches.ReadOnly = batchFiles.ReadOnly = true;
            batches.Columns.Add(ViewColumn("执行时间", 35));
            batches.Columns.Add(ViewColumn("文件数", 17));
            batches.Columns.Add(ViewColumn("状态", 48));
            batchFiles.Columns.Add(ViewColumn("原路径", 35));
            batchFiles.Columns.Add(ViewColumn("归档路径", 35));
            batchFiles.Columns.Add(ViewColumn("状态", 30));
            batches.SelectionChanged += delegate { ShowBatchDetails(); };
            split.Controls.Add(batches, 0, 0);
            split.Controls.Add(batchFiles, 0, 1);
            layout.Controls.Add(split, 0, 1);

            var actions = Actions();
            undo.Click += async delegate { await UndoBatch(); };
            ConfigureStatus(historyStatus);
            actions.Controls.AddRange(new Control[] { undo, historyStatus });
            layout.Controls.Add(actions, 0, 2);
            return layout;
        }

        private ArchiveSettings Settings()
        {
            return new ArchiveSettings
            {
                Source = selection == null ? source.Text.Trim() : engine.LoadSettings().Source,
                Destination = destination.Text.Trim(),
                Rules = rules.ToList()
            };
        }

        private async Task RunPreview()
        {
            ArchiveSettings settings = Settings();
            string[] files = selection;
            InvalidatePlan();
            await Work(delegate
            {
                ArchivePlan plan = engine.Preview(settings, files);
                engine.SaveSettings(settings);
                return plan;
            }, delegate(ArchivePlan plan)
            {
                FillPreview(plan.Entries);
                summary.Text = plan.Entries.Count(row => row.State == "ready") + " 个可移动 · " +
                    plan.Entries.Count(row => row.State == "blocked") + " 个跳过 · " + plan.Ignored + " 个未匹配";
            }, summary);
        }

        private void FillPreview(IEnumerable<ArchiveEntry> entries)
        {
            preview.SuspendLayout();
            preview.Rows.Clear();
            foreach (ArchiveEntry entry in entries)
            {
                bool ready = entry.State == "ready";
                int index = preview.Rows.Add(ready, Path.GetFileName(entry.Source), Path.GetDirectoryName(entry.Source),
                    entry.Target == null ? "" : Path.GetDirectoryName(entry.Target), DisplayState(entry));
                DataGridViewRow row = preview.Rows[index];
                row.Tag = entry;
                row.Cells[0].ReadOnly = !ready;
                row.Cells[1].ToolTipText = entry.Source;
                row.Cells[2].ToolTipText = entry.Source;
                row.Cells[3].ToolTipText = entry.Target;
                row.Cells[4].ToolTipText = entry.Detail;
            }
            preview.ResumeLayout();
            UpdateMoveButton();
        }

        private void InvalidatePlan()
        {
            preview.Rows.Clear();
            summary.Text = "点击“预览归档”查看文件去向。";
            UpdateMoveButton();
        }

        private void UpdateMoveButton()
        {
            move.Enabled = !busy && preview.Rows.Cast<DataGridViewRow>().Any(row => !row.Cells[0].ReadOnly && Equals(row.Cells[0].Value, true));
        }

        private async Task MoveSelection()
        {
            var selected = preview.Rows.Cast<DataGridViewRow>().Where(row => !row.Cells[0].ReadOnly && Equals(row.Cells[0].Value, true))
                .Select(row => (ArchiveEntry)row.Tag).Where(item => item != null && item.State == "ready").ToList();
            if (selected.Count == 0 || MessageBox.Show(this, "按预览移动 " + selected.Count + " 个文件？", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                return;
            InvalidatePlan();
            await Work(delegate { return engine.Execute(selected); }, delegate(ArchiveBatch batch)
            {
                FillPreview(batch.Entries);
                summary.Text = batch.Entries.Count(row => row.State == "moved") + " 个已移动 · " +
                    batch.Entries.Count(row => row.State == "failed") + " 个失败";
            }, summary);
        }

        private async Task RefreshHistory()
        {
            await Work(engine.History, delegate(List<ArchiveBatch> history)
            {
                batches.Rows.Clear();
                foreach (ArchiveBatch batch in history)
                {
                    int index = batches.Rows.Add(batch.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"), batch.Entries.Count,
                        batch.Entries.Count(item => item.State == "moved") + " 个已移动 · " +
                        batch.Entries.Count(item => item.State == "undone") + " 个已撤销 · " +
                        batch.Entries.Count(item => item.State == "pending" || item.State == "undoing" || item.State == "failed") + " 个待检查或失败");
                    batches.Rows[index].Tag = batch;
                }
                historyStatus.Text = history.Count == 0 ? "暂无归档记录。" : "选择一条记录查看文件明细。";
                ShowBatchDetails();
            }, historyStatus);
        }

        private ArchiveBatch CurrentBatch()
        {
            return batches.CurrentRow == null ? null : batches.CurrentRow.Tag as ArchiveBatch;
        }

        private void ShowBatchDetails()
        {
            ArchiveBatch batch = CurrentBatch();
            batchFiles.Rows.Clear();
            if (batch != null)
                foreach (ArchiveEntry item in batch.Entries)
                    batchFiles.Rows.Add(item.Source, item.Target, DisplayState(item));
            undo.Enabled = !busy && batch != null && batch.Entries.Any(item => item.State == "moved" || item.State == "pending" || item.State == "undoing");
        }

        private async Task UndoBatch()
        {
            ArchiveBatch batch = CurrentBatch();
            if (batch == null || MessageBox.Show(this, "把该批次中可撤销的文件移回原位置？", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                return;
            await Work(delegate { return engine.Undo(batch); }, delegate { ShowBatchDetails(); }, historyStatus);
            await RefreshHistory();
            historyStatus.Text = batch.Entries.Count(item => item.State == "undone") + " 个已撤销。未恢复的文件请查看明细。";
        }

        private async Task Work<T>(Func<T> task, Action<T> done, Label status)
        {
            if (busy) return;
            busy = true;
            views.Enabled = false;
            navPanel.Enabled = false;
            status.Text = "处理中…";
            UseWaitCursor = true;
            try
            {
                T result = await Task.Run(delegate
                {
                    const int backgroundBegin = 0x10000;
                    const int backgroundEnd = 0x20000;
                    IntPtr threadHandle = GetCurrentThread();
                    bool ioAndCpuReduced = SetThreadPriority(threadHandle, backgroundBegin);
                    Thread thread = Thread.CurrentThread;
                    ThreadPriority previous = thread.Priority;
                    try
                    {
                        if (!ioAndCpuReduced) thread.Priority = ThreadPriority.BelowNormal;
                        return task();
                    }
                    finally
                    {
                        if (ioAndCpuReduced) SetThreadPriority(threadHandle, backgroundEnd);
                        else thread.Priority = previous;
                    }
                });
                done(result);
            }
            catch (Exception error)
            {
                status.Text = error.Message;
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                busy = false;
                views.Enabled = true;
                navPanel.Enabled = true;
                UseWaitCursor = false;
                UpdateMoveButton();
                undo.Enabled = CurrentBatch() != null && CurrentBatch().Entries.Any(item => item.State == "moved" || item.State == "pending" || item.State == "undoing");
            }
        }

        private static string DisplayState(ArchiveEntry item)
        {
            if (!String.IsNullOrEmpty(item.Detail)) return item.Detail;
            switch (item.State)
            {
                case "ready": return "可移动";
                case "moved": return "已移动";
                case "undone": return "已撤销";
                case "failed": return "未移动";
                default: return "待检查";
            }
        }

        private static TableLayoutPanel Stack(int columns)
        {
            return new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, Margin = Padding.Empty };
        }

        private static TableLayoutPanel PageLayout(int rows)
        {
            var result = Stack(1);
            result.RowCount = rows;
            result.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            result.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            result.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return result;
        }

        private static FlowLayoutPanel Actions()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, Height = 43, Margin = new Padding(0, 13, 0, 0), WrapContents = false };
        }

        private static Label TextLabel(string text, bool muted)
        {
            return new Label { AutoSize = true, Text = text, ForeColor = muted ? Muted : Ink, Margin = new Padding(0, 2, 0, 6) };
        }

        private static void ConfigureStatus(Label label)
        {
            label.AutoSize = true;
            label.ForeColor = Muted;
            label.Margin = new Padding(10, 11, 0, 0);
        }

        private static Button ActionButton(string text, bool primary = false)
        {
            return new ArchiveButton { Text = text, Primary = primary, AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
        }

        private static DataGridView Grid()
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0), RowHeadersVisible = false,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Color.White,
                GridColor = Color.FromArgb(228, 236, 234), BorderStyle = BorderStyle.None,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = 42, EnableHeadersVisualStyles = false
            };
            grid.RowTemplate.Height = 39;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(232, 241, 239);
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            grid.DefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.Padding = new Padding(9, 0, 8, 0);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(224, 242, 238);
            grid.DefaultCellStyle.SelectionForeColor = Ink;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 252, 250);
            return grid;
        }

        private static DataGridViewTextBoxColumn ViewColumn(string header, float weight)
        {
            return new DataGridViewTextBoxColumn
            {
                HeaderText = header, ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable
            };
        }
    }
}
