using System.Text.Json;

namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private void ShowHistory()
    {
        if (busy)
            return;
        using var dialog = new HistoryWindow(this);
        dialog.ShowDialog(this);
    }

    private sealed class HistoryWindow : Form
    {
        private readonly ChatWindow owner;
        private readonly Service[] services;
        private readonly string path;
        private List<HistoryEntry> entries;
        private readonly TextBox search = new() { Width = 235, PlaceholderText = "搜索标题或对话正文" };
        private readonly ComboBox filter = new() { Width = 110, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox source = new() { Width = 105, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox topic = new() { Width = 175, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ListView results = new()
        {
            Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details, FullRowSelect = true,
            MultiSelect = true, HideSelection = false
        };
        private readonly TextBox preview = new()
        {
            Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true
        };
        private readonly Label status = new() { AutoSize = true, Padding = new Padding(0, 3, 0, 0) };
        private readonly Button import = ButtonFor("导入官方导出包", 124, primary: true);
        private readonly Button capture = ButtonFor("收录对话", 86);
        private readonly Button open = ButtonFor("打开原对话", 100);
        private readonly Button edit = ButtonFor("编辑本地记录", 116);
        private readonly Button attach = ButtonFor("归入话题", 90);
        private readonly Button attachNew = ButtonFor("新建话题并归组", 132);
        private bool loading;
        private bool readable = true;

        internal HistoryWindow(ChatWindow owner)
        {
            this.owner = owner;
            services = owner.panes.Select(pane => pane.Service).ToArray();
            path = Path.Combine(owner.root, "history.json");
            try
            {
                entries = owner.ReadHistory();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                entries = [];
                readable = false;
            }

            Text = "历史对话";
            Font = owner.Font;
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            BackColor = Paper;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1020, 665);
            MinimumSize = new Size(850, 510);
            Build();
            RefreshList();
            if (!readable)
                status.Text = "本地历史库无法读取，已保留原文件。";
            ResumeLayout(performLayout: true);
        }

        private void Build()
        {
            var frame = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Dock = DockStyle.Fill, Padding = new Padding(14) };
            frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlRowHeight));
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlRowHeight));
            frame.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(frame);

            filter.Items.Add("全部平台");
            filter.Items.AddRange(services.Select(service => service.Name).ToArray());
            filter.SelectedIndex = 0;
            source.Items.AddRange(services.Select(service => service.Name).ToArray());
            source.SelectedIndex = Math.Max(0, owner.selected - 1);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            StyleChoice(filter);
            StyleChoice(source);
            StyleChoice(topic);
            bar.Controls.AddRange([filter, TextField(search), import, source, capture]);
            frame.Controls.Add(bar, 0, 0);
            search.TextChanged += (_, _) => RefreshList();
            filter.SelectedIndexChanged += (_, _) => RefreshList();
            import.Click += async (_, _) => await ImportAsync();
            capture.Click += (_, _) => CaptureCurrentThread();

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 7, Width = 920,
                SplitterDistance = 470, Panel1MinSize = 225, Panel2MinSize = 225 };
            results.Columns.Add("标题", 250);
            results.Columns.Add("平台", 78);
            results.Columns.Add("日期", 112);
            results.SelectedIndexChanged += (_, _) => ShowSelection();
            results.DoubleClick += (_, _) => OpenSelected();
            split.Panel1.Controls.Add(results);
            split.Panel2.Controls.Add(preview);
            frame.Controls.Add(split, 0, 1);

            topic.Items.AddRange(owner.topics.Where(item => item.ArchivedAt is null).Cast<object>().ToArray());
            if (topic.Items.Count > 0)
                topic.SelectedIndex = Math.Max(0, owner.activeTopic is null ? -1 : topic.Items.IndexOf(owner.activeTopic));
            topic.SelectedIndexChanged += (_, _) => ShowSelection();
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
            actions.Controls.AddRange([open, edit, topic, attach, attachNew]);
            frame.Controls.Add(actions, 0, 2);
            frame.Controls.Add(status, 0, 3);
            open.Click += (_, _) => OpenSelected();
            edit.Click += (_, _) =>
            {
                if (Selected() is { } entry)
                    EditEntry(FindService(entry), entry.Url, entry.Title, entry);
            };
            attach.Click += (_, _) => AttachSelected(create: false);
            attachNew.Click += (_, _) => AttachSelected(create: true);
        }

        private HistoryEntry? Selected() =>
            results.SelectedItems.Count == 1 ? results.SelectedItems[0].Tag as HistoryEntry : null;

        private HistoryEntry[] SelectedEntries() =>
            results.SelectedItems.Cast<ListViewItem>().Select(item => (HistoryEntry)item.Tag!).ToArray();

        private Service FindService(HistoryEntry entry) =>
            services.First(service => service.Key == entry.ServiceKey);

        private void RefreshList(string? selectId = null)
        {
            var selectedIds = selectId is null
                ? SelectedEntries().Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>([selectId], StringComparer.Ordinal);
            var key = filter.SelectedIndex > 0 ? services[filter.SelectedIndex - 1].Key : null;
            var query = search.Text.Trim();
            results.BeginUpdate();
            try
            {
                results.Items.Clear();
                foreach (var entry in entries.Where(entry => services.Any(service => service.Key == entry.ServiceKey) &&
                    (key is null || entry.ServiceKey == key) &&
                    (query.Length == 0 || entry.DisplayTitle.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                     entry.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                     entry.Notes.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
                    .OrderByDescending(entry => entry.Updated).ThenBy(entry => entry.DisplayTitle))
                {
                    var item = new ListViewItem([entry.DisplayTitle, FindService(entry).Name,
                        entry.Updated?.ToLocalTime().ToString("yyyy-MM-dd") ?? ""]) { Tag = entry };
                    results.Items.Add(item);
                    if (selectedIds.Contains(entry.Id))
                        item.Selected = true;
                }
            }
            finally
            {
                results.EndUpdate();
            }

            if (results.SelectedItems.Count == 0 && results.Items.Count > 0)
                results.Items[0].Selected = true;
            ShowSelection();
            status.Text = entries.Count == 0
                ? "导入 ChatGPT 或 Gemini 的官方导出包，或收录已打开的官网对话。"
                : $"显示 {results.Items.Count} 条，共 {entries.Count} 条 · 按 Ctrl 或 Shift 多选归组";
        }

        private void ShowSelection()
        {
            var entry = Selected();
            preview.Text = entry is null ? "" : FormatHistory(entry);
            if (entry is not null && preview.Text.Length == 0)
                preview.Text = "已收录对话链接。点「打开原对话」查看正文。";
            if (results.SelectedItems.Count > 1)
                preview.Text = $"{results.SelectedItems.Count} 条已选{Environment.NewLine}{Environment.NewLine}" +
                    string.Join(Environment.NewLine, SelectedEntries().Select(item => $"{FindService(item).Name} · {item.DisplayTitle}"));

            var hasLink = entry is not null && CheckedLink(entry) is not null;
            open.Enabled = hasLink;
            topic.Enabled = owner.topicStorageAvailable && topic.Items.Count > 0;
            var canGroup = !loading && owner.topicStorageAvailable && results.SelectedItems.Count > 0;
            attach.Enabled = canGroup && topic.SelectedIndex >= 0;
            attachNew.Enabled = canGroup;
            edit.Enabled = readable && !loading && entry is not null;
            import.Enabled = readable && !loading;
            capture.Enabled = readable && !loading;
        }

        private string? CheckedLink(HistoryEntry entry) =>
            Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri) ? FindService(entry).ThreadUrl(uri) : null;

        private void OpenSelected()
        {
            if (Selected() is not { } entry || CheckedLink(entry) is not { } url)
                return;

            var index = Array.FindIndex(services, service => service.Key == entry.ServiceKey);
            var pane = owner.panes[index];
            if (!owner.IsPlatformEnabled(pane.Service))
            {
                status.Text = $"先在平台管理里启用 {pane.Service.Name}，再打开原对话。";
                return;
            }
            if (pane.View.CoreWebView2 is null)
            {
                status.Text = "官网窗口暂未就绪，请稍后重试。";
                return;
            }

            var branch = owner.activeTopic?.ForUrl(pane.Service, url);
            if (branch is null)
            {
                owner.SelectTopic(null);
                branch = TopicConversation.FromHistory(entry with { Url = url });
            }
            owner.ShowBranch(pane, branch);
            owner.selected = index + 1;
            owner.UpdateNavigation();
            owner.ArrangePanes();
            owner.UpdateBranchControls();
            Close();
        }

        private void AttachSelected(bool create)
        {
            var items = SelectedEntries()
                .Select(entry => TopicConversation.FromHistory(entry with { Url = CheckedLink(entry) })).ToArray();
            if (items.Length == 0 || !owner.topicStorageAvailable)
                return;

            if (create)
            {
                if (owner.AskTopicName(this) is not { } name)
                    return;
                if (owner.SaveNewTopic(name, items) is not { } created)
                {
                    status.Text = owner.notice.Text;
                    return;
                }
                topic.Items.Insert(0, created);
                topic.SelectedItem = created;
                owner.viewingArchive = false;
                owner.topicSearch.Clear();
                owner.SelectTopic(created);
                status.Text = $"已将 {created.Conversations.Count} 条对话归入「{created.Name}」。";
                return;
            }

            if (topic.SelectedItem is not Topic target)
                return;

            var original = target.Conversations.ToList();
            var added = items.Count(target.Add);
            if (added == 0)
            {
                status.Text = $"所选对话已在「{target.Name}」中。";
                return;
            }
            if (!owner.PersistTopics())
            {
                target.Conversations = original;
                status.Text = owner.notice.Text;
                return;
            }
            if (owner.activeTopic == target)
            {
                foreach (var pane in owner.panes)
                    if (pane.Branch is null && pane.Service.IsChatHome(pane.View.Source) && target.Primary(pane.Service) is { } primary)
                        owner.ShowBranch(pane, primary);
                owner.UpdateBranchControls();
            }
            status.Text = $"已将 {added} 条对话归入「{target.Name}」。";
        }

        private void CaptureCurrentThread()
        {
            var pane = owner.panes[source.SelectedIndex];
            var url = pane.Navigating ? null : pane.Service.ThreadUrl(pane.View.Source);
            var title = url is null ? null : pane.View.CoreWebView2?.DocumentTitle;
            var existing = url is null ? null : entries.Find(entry =>
                entry.Id == HistoryEntry.ForThread(pane.Service, url, "", "", null).Id);
            EditEntry(pane.Service, url, existing?.Title ?? title, existing);
        }

        private void EditEntry(Service service, string? url, string? title, HistoryEntry? existing)
        {
            using var dialog = new Form
            {
                Text = $"{(existing is null ? "收录" : "编辑")} {service.Name} 对话",
                ClientSize = new Size(515, 300), MinimumSize = new Size(480, 325),
                Font = Font, StartPosition = FormStartPosition.CenterParent, BackColor = Paper
            };
            dialog.SuspendLayout();
            dialog.AutoScaleMode = AutoScaleMode.Dpi;
            dialog.AutoScaleDimensions = new SizeF(96, 96);
            var fields = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12),
                ColumnCount = 1, RowCount = 5 };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlRowHeight));
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlRowHeight));
            fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlRowHeight));
            var titleBox = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "对话标题", Text = existing?.DisplayTitle ?? title ?? "", MaxLength = 250 };
            var urlBox = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "粘贴此平台的官网对话网址（可选）",
                ReadOnly = existing is not null, Text = url ?? "" };
            var notes = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical,
                PlaceholderText = "粘贴对话原文，或写下本地备注（可选）", Text = existing?.Notes.ReplaceLineEndings() ?? "" };
            var hint = new Label { Dock = DockStyle.Fill, ForeColor = RailColor, TextAlign = ContentAlignment.MiddleLeft };
            var ok = ButtonFor("保存", 90, primary: true);
            ok.Anchor = AnchorStyles.Right;
            ok.Click += (_, _) =>
            {
                var name = titleBox.Text.Trim();
                var pasted = notes.Text.Trim();
                var cleanUrl = Uri.TryCreate(urlBox.Text.Trim(), UriKind.Absolute, out var cleaned) ? service.ThreadUrl(cleaned) : null;
                if (name.Length == 0 || (urlBox.TextLength > 0 && cleanUrl is null) ||
                    (cleanUrl is null && pasted.Length == 0 && string.IsNullOrWhiteSpace(existing?.Text)))
                {
                    hint.Text = "请填写标题，并提供可识别的网址或对话文本。";
                    return;
                }

                var basis = existing ?? (cleanUrl is null
                    ? new HistoryEntry($"{service.Key}:local:{Guid.NewGuid():N}", service.Key, name, null, "", null)
                    : HistoryEntry.ForThread(service, cleanUrl, name, "", null));
                var previous = entries.Find(entry => entry.Id == basis.Id) ?? basis;
                var revised = previous with { CustomTitle = name, Notes = pasted, Updated = previous.Updated ?? DateTimeOffset.Now };
                var next = entries.Where(entry => entry.Id != revised.Id).Append(revised).ToList();
                if (Persist(next))
                {
                    dialog.DialogResult = DialogResult.OK;
                    filter.SelectedIndex = Array.IndexOf(services, service) + 1;
                    search.Clear();
                    RefreshList(revised.Id);
                    status.Text = "已收录到本地历史。";
                }
                else
                    hint.Text = status.Text;
            };
            var titleField = TextField(titleBox);
            var urlField = TextField(urlBox);
            titleField.Anchor = urlField.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            titleField.Margin = urlField.Margin = Padding.Empty;
            fields.Controls.Add(titleField, 0, 0);
            fields.Controls.Add(urlField, 0, 1);
            fields.Controls.Add(notes, 0, 2);
            fields.Controls.Add(hint, 0, 3);
            fields.Controls.Add(ok, 0, 4);
            dialog.Controls.Add(fields);
            dialog.ResumeLayout(performLayout: true);
            dialog.ShowDialog(this);
        }

        private async Task ImportAsync()
        {
            using var picker = new OpenFileDialog
            {
                Title = "选择 ChatGPT 或 Gemini 官方导出文件",
                Filter = "官方导出包或 JSON (*.zip;*.json)|*.zip;*.json", Multiselect = true
            };
            if (picker.ShowDialog(this) != DialogResult.OK)
                return;

            loading = true;
            ShowSelection();
            status.Text = "正在读取本地导出…";
            try
            {
                var files = picker.FileNames;
                var parsed = await Task.Run(() => files.SelectMany(HistoryImport.Read).ToArray());
                var next = entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
                var added = 0;
                foreach (var row in parsed)
                {
                    if (next.TryGetValue(row.Id, out var previous))
                    {
                        // An older or partial export must not replace newer text or local notes.
                        var text = row.Updated >= previous.Updated || previous.Text.Length == 0 ? row.Text : previous.Text;
                        next[row.Id] = previous with
                        {
                            Title = row.Updated >= previous.Updated ? row.Title : previous.Title,
                            Url = previous.Url ?? row.Url,
                            Text = text.Length == 0 ? previous.Text : text,
                            Updated = previous.Updated is null || row.Updated > previous.Updated ? row.Updated : previous.Updated
                        };
                    }
                    else
                    {
                        next.Add(row.Id, row);
                        added++;
                    }
                }

                if (Persist(next.Values.ToList()))
                {
                    filter.SelectedIndex = 0;
                    search.Clear();
                    RefreshList();
                    status.Text = $"读取 {parsed.Length} 条，新增 {added} 条，重复记录已合并。";
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                status.Text = $"导入失败 · {ex.Message}";
            }
            finally
            {
                loading = false;
                if (!IsDisposed)
                    ShowSelection();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (loading && e.CloseReason == CloseReason.UserClosing)
                e.Cancel = true;
        }

        private bool Persist(List<HistoryEntry> next)
        {
            try
            {
                var staging = path + ".tmp";
                File.WriteAllText(staging, JsonSerializer.Serialize(next));
                File.Move(staging, path, overwrite: true);
                entries = next;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                status.Text = $"保存历史失败 · {ex.Message}";
                return false;
            }
        }
    }
}

