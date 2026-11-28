using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

[assembly: AssemblyTitle("Log Examiner")]
[assembly: AssemblyProduct("Log Examiner")]
[assembly: AssemblyDescription("Windows log viewer")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0")]

namespace LogExaminer {
    enum Level { Error, Warning, Info, Debug, Other }

    sealed class Entry {
        public DateTime? Time;
        public Level Level;
        public string Source = "";
        public string Message = "";
    }

    sealed class LogParser {
        static readonly Regex cm = new Regex(@"<!\[LOG\[(.*?)\]LOG\]!>\s*<([^>]+)>", RegexOptions.Singleline | RegexOptions.Compiled);
        static readonly Regex attr = new Regex("(\\w+)=\"([^\"]*)\"", RegexOptions.Compiled);
        static readonly Regex stamp = new Regex(@"^\s*\[?(\d{4}[-/]\d{2}[-/]\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[.,]\d+)?(?:Z|[+-]\d{2}:?\d{2})?|\d{4}[-/]\d{2}[-/]\d{2})(?=\s|\]|$)", RegexOptions.Compiled);
        static readonly Regex severity = new Regex(@"^\s*(?:[-:|]\s*)?\[?(FATAL|CRITICAL|ERROR|ERR|WARNING|WARN|INFORMATION|INFO|DEBUG|TRACE|VERBOSE)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        string pending;
        public LogParser Copy() { return (LogParser)MemberwiseClone(); }
        public bool HasPending { get { return pending != null; } }

        public void Parse(string line, List<Entry> entries) {
            if (pending != null) {
                if (line.StartsWith("<![LOG[", StringComparison.Ordinal)) EmitIncomplete(entries);
                else line = pending + "\n" + line;
            }
            pending = null;
            Match record = cm.Match(line);
            if (record.Success) {
                var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match field in attr.Matches(record.Groups[2].Value))
                    fields[field.Groups[1].Value] = field.Groups[2].Value;
                string time = Field(fields, "time");
                int offset = time.IndexOfAny(new[] { '+', '-' });
                if (offset >= 0) time = time.Substring(0, offset);
                DateTime parsed;
                string type = Field(fields, "type");
                entries.Add(new Entry {
                    Time = DateTime.TryParseExact(Field(fields, "date") + " " + time,
                        new[] { "M-d-yyyy H:mm:ss.FFFFFFF", "M-d-yyyy H:mm:ss" },
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed) ? (DateTime?)parsed : null,
                    Level = type == "3" ? Level.Error : type == "2" ? Level.Warning : type == "1" ? Level.Info : Level.Other,
                    Source = Field(fields, "component"),
                    Message = record.Groups[1].Value
                });
            } else if (line.StartsWith("<![LOG[", StringComparison.Ordinal)) {
                pending = line;
            } else if (line.Length > 0) {
                Match date = stamp.Match(line);
                DateTime parsed;
                Match tag = severity.Match(date.Success ? line.Substring(date.Length).TrimStart(']') : line);
                entries.Add(new Entry {
                    Time = date.Success && DateTime.TryParse(date.Groups[1].Value.Replace(',', '.'),
                        CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsed) ? (DateTime?)parsed : null,
                    Level = tag.Success ? ParseLevel(tag.Groups[1].Value) : Level.Other,
                    Message = line
                });
            }
        }

        public void EmitIncomplete(List<Entry> entries) {
            if (pending == null) return;
            entries.Add(new Entry { Message = pending });
            pending = null;
        }

        static string Field(Dictionary<string, string> fields, string name) {
            string value;
            return fields.TryGetValue(name, out value) ? value : "";
        }

        static Level ParseLevel(string token) {
            switch (token.ToUpperInvariant()) {
                case "FATAL": case "CRITICAL": case "ERROR": case "ERR": return Level.Error;
                case "WARNING": case "WARN": return Level.Warning;
                case "INFO": case "INFORMATION": return Level.Info;
                default: return Level.Debug;
            }
        }
    }

    sealed class LogFile : IDisposable {
        readonly string path;
        FileStream stream;
        StreamReader reader;
        DateTime created;
        string fragment = "";
        LogParser parser = new LogParser();
        public readonly List<Entry> Entries = new List<Entry>();
        public bool MoreData { get; private set; }
        public LogFile(string path) { this.path = path; }

        public bool Read() {
            DateTime creation = File.GetCreationTimeUtc(path);
            long length = new FileInfo(path).Length;
            bool changed = false;
            if (stream == null || length < stream.Position || created != creation) {
                Dispose();
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                reader = new StreamReader(stream, Encoding.UTF8, true);
                created = creation;
                Entries.Clear();
                fragment = "";
                parser = new LogParser();
                changed = true;
            }
            char[] chunk = new char[32768];
            var buffer = new StringBuilder(fragment);
            int count;
            int remaining = 1024 * 1024;
            while (remaining > 0 && (count = reader.Read(chunk, 0, Math.Min(chunk.Length, remaining))) > 0) {
                remaining -= count;
                for (int i = 0; i < count; i++) {
                    if (chunk[i] == '\n') {
                        parser.Parse(buffer.ToString().TrimEnd('\r'), Entries);
                        buffer.Clear();
                    } else buffer.Append(chunk[i]);
                }
                changed = true;
            }
            fragment = buffer.ToString();
            MoreData = remaining == 0;
            return changed;
        }

        public void AppendPreview(List<Entry> target) {
            if (MoreData) return;
            if (fragment.Length > 0) {
                // Clone the parser so incoming bytes can still complete the current record.
                var previewParser = parser.Copy();
                previewParser.Parse(fragment.TrimEnd('\r'), target);
                previewParser.EmitIncomplete(target);
            } else if (parser.HasPending) parser.Copy().EmitIncomplete(target);
        }

        public void Dispose() {
            if (reader != null) reader.Dispose();
            else if (stream != null) stream.Dispose();
            reader = null;
            stream = null;
        }
    }
}

namespace LogExaminer {
    sealed class Viewer : Form {
        static readonly Color Ink = Color.FromArgb(29, 42, 59);
        static readonly Color Muted = Color.FromArgb(85, 101, 120);
        static readonly Color Surface = Color.FromArgb(244, 247, 251);
        readonly TextBox search = new TextBox { Width = 240 };
        readonly ComboBox level = new ComboBox { Width = 103, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly DateTimePicker from = DatePicker();
        readonly DateTimePicker to = DatePicker();
        readonly CheckBox follow = new CheckBox { Text = "Follow tail", Checked = true, AutoSize = true };
        readonly CheckBox live = new CheckBox { Text = "Live refresh", Checked = true, AutoSize = true };
        readonly Label fileName = new Label { AutoSize = true, ForeColor = Color.White };
        readonly ToolStripStatusLabel status = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly DataGridView grid = new DataGridView();
        readonly TextBox detail = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, BorderStyle = BorderStyle.None };
        readonly Timer timer = new Timer { Interval = 600 };
        readonly List<Entry> visible = new List<Entry>();
        readonly CheckBox darkToggle = new CheckBox { Text = "Dark mode", AutoSize = true };
        readonly Label detailTitle = new Label { Dock = DockStyle.Top, Height = 28, Text = "Selected entry" };
        readonly string settingsPath;
        bool dark;
        SplitContainer split;
        LogFile log;
        string path;
        bool refreshing;

        public Viewer(string initialPath, string themePath = null) {
            settingsPath = themePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraceDesk", "theme.txt");
            Text = "Log Examiner 1.0";
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Segoe UI", 10);
            ForeColor = Ink;
            BackColor = Surface;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1160, 740);
            MinimumSize = new Size(850, 500);
            AllowDrop = true;
            KeyPreview = true;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            Controls.Add(layout);

            var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.FromArgb(21, 34, 53), Padding = new Padding(19, 8, 16, 7) };
            var title = new Label { Text = "Log Examiner", Dock = DockStyle.Top, Height = 30, Font = new Font("Segoe UI Semibold", 17), ForeColor = Color.White };
            fileName.Text = "Open a log or drop one here";
            fileName.Dock = DockStyle.Fill;
            fileName.ForeColor = Color.FromArgb(190, 205, 223);
            header.Controls.Add(fileName);
            header.Controls.Add(title);
            layout.Controls.Add(header, 0, 0);

            var actions = Row();
            actions.Controls.Add(MakeButton("Open log", delegate { Open(); }, true));
            actions.Controls.Add(MakeButton("Reload", delegate { if (path != null) LoadPath(path); }));
            actions.Controls.Add(MakeButton("Export CSV", delegate { Export(); }));
            actions.Controls.Add(MakeButton("Copy entry", delegate { Copy(); }));
            actions.Controls.Add(live);
            actions.Controls.Add(follow);
            actions.Controls.Add(darkToggle);
            layout.Controls.Add(actions, 0, 1);

            var filters = Row();
            level.Items.AddRange(new object[] { "All types", "Error", "Warning", "Info", "Debug", "Other" });
            level.SelectedIndex = 0;
            filters.Controls.Add(Caption("Search"));
            filters.Controls.Add(search);
            filters.Controls.Add(Caption("Type"));
            filters.Controls.Add(level);
            filters.Controls.Add(Caption("From"));
            filters.Controls.Add(from);
            filters.Controls.Add(Caption("To"));
            filters.Controls.Add(to);
            filters.Controls.Add(MakeButton("Clear", delegate {
                search.Clear();
                level.SelectedIndex = 0;
                from.Checked = false;
                to.Checked = false;
                UpdateView(false);
            }));
            layout.Controls.Add(filters, 0, 2);

            grid.Dock = DockStyle.Fill;
            grid.Margin = Padding.Empty;
            grid.BackgroundColor = Color.White;
            grid.BorderStyle = BorderStyle.None;
            grid.RowHeadersVisible = false;
            grid.ReadOnly = true;
            grid.VirtualMode = true;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(225, 233, 244);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            grid.ColumnHeadersHeight = 32;
            grid.RowTemplate.Height = 26;
            grid.GridColor = Color.FromArgb(233, 238, 244);
            grid.DefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(36, 85, 156);
            grid.DefaultCellStyle.SelectionForeColor = Color.White;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 253);
            AddColumn("Timestamp", 183);
            AddColumn("Type", 88);
            AddColumn("Component", 150);
            AddColumn("Message", 0);
            grid.CellValueNeeded += delegate(object sender, DataGridViewCellValueEventArgs e) {
                if (e.RowIndex >= visible.Count) return;
                Entry entry = visible[e.RowIndex];
                switch (e.ColumnIndex) {
                    case 0: e.Value = entry.Time.HasValue ? entry.Time.Value.ToString("yyyy-MM-dd HH:mm:ss.fff") : ""; break;
                    case 1: e.Value = entry.Level; break;
                    case 2: e.Value = entry.Source; break;
                    case 3: e.Value = entry.Message.Replace("\r", "").Replace("\n", "  "); break;
                }
            };
            grid.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e) {
                if (e.RowIndex >= visible.Count) return;
                switch (visible[e.RowIndex].Level) {
                    case Level.Error: e.CellStyle.BackColor = dark ? Color.FromArgb(75, 35, 47) : Color.FromArgb(255, 229, 230); e.CellStyle.ForeColor = dark ? Color.FromArgb(255, 194, 201) : Color.FromArgb(136, 25, 38); break;
                    case Level.Warning: e.CellStyle.BackColor = dark ? Color.FromArgb(70, 52, 29) : Color.FromArgb(255, 245, 217); e.CellStyle.ForeColor = dark ? Color.FromArgb(255, 220, 155) : Color.FromArgb(109, 71, 12); break;
                    case Level.Debug: e.CellStyle.ForeColor = dark ? Color.FromArgb(164, 183, 207) : Muted; break;
                }
            };
            grid.SelectionChanged += delegate { ShowDetail(); };
            grid.CellMouseDown += delegate { follow.Checked = false; };

            split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Margin = Padding.Empty, SplitterWidth = 6, BackColor = Surface };
            split.Panel1.Controls.Add(grid);
            var detailPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 3, 14, 9), BackColor = Color.White };
            detailTitle.ForeColor = Muted;
            detail.Font = new Font("Consolas", 10);
            detail.BackColor = Color.White;
            detail.ForeColor = Ink;
            detailPanel.Controls.Add(detail);
            detailPanel.Controls.Add(detailTitle);
            split.Panel2.Controls.Add(detailPanel);
            layout.Controls.Add(split, 0, 3);
            var footer = new StatusStrip { SizingGrip = false, Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Muted };
            footer.Items.Add(status);
            layout.Controls.Add(footer, 0, 4);

            darkToggle.Checked = LoadTheme();
            ApplyTheme(layout, header, detailPanel);
            darkToggle.CheckedChanged += delegate {
                ApplyTheme(layout, header, detailPanel);
                SaveTheme();
            };

            search.TextChanged += delegate { UpdateView(false); };
            level.SelectedIndexChanged += delegate { UpdateView(false); };
            from.ValueChanged += delegate { UpdateView(false); };
            to.ValueChanged += delegate { UpdateView(false); };
            follow.CheckedChanged += delegate { if (follow.Checked) ScrollToTail(); };
            timer.Tick += delegate { if (live.Checked || (log != null && log.MoreData)) Read(); };
            DragEnter += delegate(object sender, DragEventArgs e) {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            DragDrop += delegate(object sender, DragEventArgs e) {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0) LoadPath(files[0]);
            };
            KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Control && e.KeyCode == Keys.O) { Open(); e.SuppressKeyPress = true; }
                if (e.Control && e.KeyCode == Keys.F) { search.Focus(); search.SelectAll(); e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.F5 && path != null) { LoadPath(path); e.SuppressKeyPress = true; }
            };
            Shown += delegate {
                split.SplitterDistance = Math.Max(100, split.Height - 145);
                if (!string.IsNullOrEmpty(initialPath)) LoadPath(initialPath);
                else UpdateView(false);
                timer.Start();
            };
            FormClosed += delegate { timer.Dispose(); if (log != null) log.Dispose(); };
        }

        bool LoadTheme() {
            try { return File.ReadAllText(settingsPath).Trim() == "dark"; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        void SaveTheme() {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
                File.WriteAllText(settingsPath, dark ? "dark" : "light");
            } catch (IOException) { status.Text = "Theme preference could not be saved."; }
            catch (UnauthorizedAccessException) { status.Text = "Theme preference could not be saved."; }
        }

        void ApplyTheme(TableLayoutPanel layout, Panel header, Panel detailPanel) {
            dark = darkToggle.Checked;
            Color surface = dark ? Color.FromArgb(22, 29, 41) : Surface;
            Color content = dark ? Color.FromArgb(28, 37, 52) : Color.White;
            Color alternate = dark ? Color.FromArgb(32, 42, 58) : Color.FromArgb(248, 250, 253);
            Color field = dark ? Color.FromArgb(38, 50, 69) : Color.White;
            Color ink = dark ? Color.FromArgb(230, 238, 249) : Ink;
            Color muted = dark ? Color.FromArgb(164, 183, 207) : Muted;
            Color border = dark ? Color.FromArgb(61, 78, 102) : Color.FromArgb(204, 216, 233);

            BackColor = surface;
            ForeColor = ink;
            header.BackColor = dark ? Color.FromArgb(14, 20, 31) : Color.FromArgb(21, 34, 53);
            for (int row = 1; row <= 2; row++) {
                foreach (Control control in layout.GetControlFromPosition(0, row).Controls) {
                    control.ForeColor = control is Label ? muted : ink;
                    var button = control as Button;
                    if (button != null) {
                        bool primary = Equals(button.Tag, true);
                        button.BackColor = primary ? Color.FromArgb(39, 91, 163) : field;
                        button.ForeColor = primary ? Color.White : ink;
                        button.FlatAppearance.BorderColor = primary ? button.BackColor : border;
                    } else if (control is TextBox || control is ComboBox) {
                        control.BackColor = field;
                    } else if (control is DateTimePicker) {
                        var picker = (DateTimePicker)control;
                        picker.CalendarMonthBackground = content;
                        picker.CalendarForeColor = ink;
                        picker.CalendarTitleBackColor = field;
                        picker.CalendarTitleForeColor = ink;
                    }
                }
            }
            split.BackColor = surface;
            grid.BackgroundColor = content;
            grid.DefaultCellStyle.BackColor = content;
            grid.DefaultCellStyle.ForeColor = ink;
            grid.AlternatingRowsDefaultCellStyle.BackColor = alternate;
            grid.GridColor = dark ? Color.FromArgb(46, 58, 78) : Color.FromArgb(233, 238, 244);
            grid.ColumnHeadersDefaultCellStyle.BackColor = dark ? field : Color.FromArgb(225, 233, 244);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = ink;
            detailPanel.BackColor = content;
            detail.BackColor = content;
            detail.ForeColor = ink;
            detailTitle.ForeColor = muted;
            status.GetCurrentParent().BackColor = surface;
            status.ForeColor = muted;
            grid.Invalidate();
        }

        static FlowLayoutPanel Row() {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(12, 7, 8, 0), WrapContents = false };
        }

        static Label Caption(string text) {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(8, 6, 2, 0), ForeColor = Muted };
        }

        static DateTimePicker DatePicker() {
            var picker = new DateTimePicker { ShowCheckBox = true, Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 128 };
            picker.Checked = false;
            return picker;
        }

        static Button MakeButton(string label, EventHandler handler, bool primary = false) {
            var button = new Button { Text = label, Tag = primary, AutoSize = true, Height = 29, FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Color.FromArgb(39, 91, 163) : Color.White,
                ForeColor = primary ? Color.White : Ink, Margin = new Padding(3, 0, 5, 0) };
            button.FlatAppearance.BorderColor = primary ? button.BackColor : Color.FromArgb(204, 216, 233);
            button.Click += handler;
            return button;
        }

        void AddColumn(string label, int width) {
            var column = new DataGridViewTextBoxColumn { HeaderText = label, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (width > 0) column.Width = width;
            else column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            grid.Columns.Add(column);
        }

        void Open() {
            using (var dialog = new OpenFileDialog { Filter = "Log and text files|*.log;*.lo_;*.txt;*.out;*.trace|All files|*.*" }) {
                if (dialog.ShowDialog(this) == DialogResult.OK) LoadPath(dialog.FileName);
            }
        }

        void LoadPath(string newPath) {
            if (log != null) log.Dispose();
            path = newPath;
            fileName.Text = newPath;
            log = new LogFile(newPath);
            UpdateView(false);
            Read();
        }

        void Read() {
            if (log == null) return;
            try {
                if (log.Read()) UpdateView(true);
                else if (status.Text.StartsWith("Reading")) UpdateView(false);
            } catch (IOException ex) { status.Text = "Reading " + Path.GetFileName(path) + ": " + ex.Message; }
            catch (UnauthorizedAccessException ex) { status.Text = "Reading " + Path.GetFileName(path) + ": " + ex.Message; }
        }

        void UpdateView(bool scroll) {
            if (from.Checked && to.Checked && from.Value.Date > to.Value.Date) scroll = false;
            int oldIndex = grid.CurrentCell == null ? -1 : grid.CurrentCell.RowIndex;
            Entry selected = oldIndex >= 0 && oldIndex < visible.Count ? visible[oldIndex] : null;
            refreshing = true;
            visible.Clear();
            var preview = new List<Entry>();
            if (log != null) {
                log.AppendPreview(preview);
                foreach (Entry entry in log.Entries) if (Matches(entry)) visible.Add(entry);
                foreach (Entry entry in preview) if (Matches(entry)) visible.Add(entry);
            }
            grid.RowCount = visible.Count;
            grid.Invalidate();
            if (visible.Count > 0) {
                int index = selected == null ? -1 : visible.IndexOf(selected);
                if (scroll && follow.Checked) ScrollToTail();
                else if (index >= 0 && index != oldIndex) grid.CurrentCell = grid[3, index];
                else if (index < 0) grid.CurrentCell = grid[3, Math.Max(0, Math.Min(oldIndex, visible.Count - 1))];
            }
            refreshing = false;
            ShowDetail();
            status.Text = log == null ? "Ready  |  Ctrl+O to open   Ctrl+F to search   F5 to reload"
                : from.Checked && to.Checked && from.Value.Date > to.Value.Date ? "Choose a To date on or after the From date."
                : string.Format("{0:N0} shown of {1:N0} entries{2}", visible.Count, log.Entries.Count + preview.Count, log.MoreData ? "  |  Loading..." : "");
        }

        bool Matches(Entry entry) {
            if (level.SelectedIndex > 0 && (int)entry.Level != level.SelectedIndex - 1) return false;
            if (from.Checked && (!entry.Time.HasValue || entry.Time.Value.Date < from.Value.Date)) return false;
            if (to.Checked && (!entry.Time.HasValue || entry.Time.Value.Date > to.Value.Date)) return false;
            string query = search.Text.Trim();
            return query.Length == 0 || entry.Message.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                || entry.Source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void ScrollToTail() {
            if (visible.Count == 0) return;
            grid.CurrentCell = grid[3, visible.Count - 1];
        }

        void ShowDetail() {
            if (refreshing) return;
            int index = grid.CurrentCell == null ? -1 : grid.CurrentCell.RowIndex;
            detail.Text = index < 0 || index >= visible.Count ? "" : visible[index].Message.Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        void Copy() {
            if (detail.TextLength == 0) return;
            try { Clipboard.SetText(detail.Text); }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = "Clipboard is busy. Try copying again."; }
        }

        void Export() {
            if (visible.Count == 0) { status.Text = "There are no visible entries to export."; return; }
            using (var dialog = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = Path.GetFileNameWithoutExtension(path) + "-filtered.csv" }) {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) {
                    status.Text = "Choose a different file name to export.";
                    return;
                }
                try {
                    using (var writer = new StreamWriter(dialog.FileName, false, new System.Text.UTF8Encoding(true))) {
                        writer.WriteLine("Timestamp,Type,Component,Message");
                        foreach (Entry entry in visible)
                            writer.WriteLine(string.Join(",", Csv(entry.Time.HasValue ? entry.Time.Value.ToString("yyyy-MM-dd HH:mm:ss.fff") : ""), Csv(entry.Level.ToString()), Csv(entry.Source), Csv(entry.Message)));
                    }
                    status.Text = string.Format("Exported {0:N0} entries", visible.Count);
                } catch (IOException ex) { status.Text = ex.Message; }
                catch (UnauthorizedAccessException ex) { status.Text = ex.Message; }
            }
        }

        static string Csv(string value) {
            var trimmed = value.TrimStart();
            if (trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        [STAThread]
        static void Main(string[] args) {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Viewer(args.Length > 0 ? args[0] : null));
        }
    }
}
