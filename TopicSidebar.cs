using System.Drawing.Drawing2D;

namespace YiboEcho;

internal static class TopicOrdering
{
    internal static void Move(List<Topic> topics, Topic topic, Guid? folderId, bool pinned, Topic? anchor = null, bool after = false)
    {
        if (topic == anchor)
            return;
        topics.Remove(topic);
        topic.FolderId = folderId;
        topic.Pinned = pinned;
        var index = anchor is not null ? topics.IndexOf(anchor) + (after ? 1 : 0) :
            topics.FindLastIndex(item => item.ArchivedAt is null && item.Pinned == pinned &&
                (pinned || item.FolderId == folderId)) + 1;
        topics.Insert(index < 0 || anchor is null && index == 0 ? topics.Count : index, topic);
    }
}

internal sealed partial class ChatWindow
{
    private sealed record SidebarGroup(bool Pinned, TopicFolder? Folder);
    private sealed record TopicDrop(TreeNode Row, Guid? FolderId, bool Pinned, Topic? Anchor, bool After);
    private const string TopicDragFormat = "YiboEcho.Topic";
    private readonly HashSet<Guid> collapsedFolders = [];
    private sealed class SidebarTree : TreeView
    {
        protected override CreateParams CreateParams
        {
            get
            {
                const int disableHorizontalScroll = 0x8000; // TVS_NOHSCROLL
                var parameters = base.CreateParams;
                parameters.Style |= disableHorizontalScroll;
                return parameters;
            }
        }
    }

    private readonly TreeView topicList = new SidebarTree
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = SidebarPaper, ForeColor = RailColor,
        DrawMode = TreeViewDrawMode.OwnerDrawAll, FullRowSelect = true, ShowLines = false, ShowRootLines = false,
        ShowPlusMinus = false, ShowNodeToolTips = true, HideSelection = false, AllowDrop = true, ItemHeight = ControlHeight
    };
    private readonly DesktopButton archiveButton = ButtonFor("归档", 94);
    private bool rebuildingTopics;
    private bool viewingArchive;
    private TreeNode? hoveredTopic;
    private Topic? draggedTopic;
    private TopicDrop? dropTarget;
    private long lastDragScroll;

    private Control BuildSidebar()
    {
        var rail = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
            Padding = new Padding(14, 17, 14, 12), BackColor = SidebarPaper, Margin = Padding.Empty };
        rail.Paint += (_, args) =>
        {
            using var edge = new Pen(Hairline);
            args.Graphics.DrawLine(edge, rail.ClientSize.Width - 1, 0, rail.ClientSize.Width - 1, rail.ClientSize.Height);
        };
        rail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        rail.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlHeight + ControlGap));
        rail.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlHeight + 15));
        rail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 3 * ControlHeight + 2 * ControlGap));
        var brand = new Panel { Dock = DockStyle.Fill };
        var mark = new Panel { Bounds = new Rectangle(3, 3, 40, 40), BackColor = Accent };
        RoundSurface(mark, 11, Accent);
        mark.Paint += (_, args) =>
        {
            var scale = mark.ClientSize.Width / 40f;
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var ink = new Pen(Surface, 1.7f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            args.Graphics.DrawArc(ink, 10 * scale, 10 * scale, 20 * scale, 20 * scale, 15, 300);
            args.Graphics.DrawArc(ink, 15 * scale, 15 * scale, 10 * scale, 10 * scale, 190, 305);
            args.Graphics.FillEllipse(Brushes.White, 19 * scale, 19 * scale, 2 * scale, 2 * scale);
        };
        brand.Controls.AddRange([
            mark,
            new Label { Text = "回响", Left = 50, Top = 1, AutoSize = true,
                ForeColor = RailColor, Font = new Font(Font.FontFamily, 15, FontStyle.Bold) },
            new Label { Text = "YiboEcho", Left = 51, Top = 28, AutoSize = true, ForeColor = MutedInk,
                Font = new Font(Font.FontFamily, 9) }
        ]);
        rail.Controls.Add(brand, 0, 0);

        var create = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2,
            Margin = new Padding(0, 0, 0, ControlGap) };
        create.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var folderColumn = new ColumnStyle(SizeType.Absolute, ControlHeight);
        create.ColumnStyles.Add(folderColumn);
        var add = ButtonFor("新建话题", 141, primary: true);
        add.Glyph = "\uE710";
        add.Dock = DockStyle.Fill;
        add.Click += (_, _) =>
        {
            if (busy || !topicStorageAvailable || AskTopicName(this) is not { } name)
                return;
            var folder = topicList.SelectedNode?.Tag switch
            {
                SidebarGroup { Folder: { } destination } => destination.Id,
                Topic row when !viewingArchive => row.FolderId,
                _ => null
            };
            if (SaveNewTopic(name, folderId: folder) is { } topic)
            {
                viewingArchive = false;
                topicSearch.Clear();
                if (folder is Guid id)
                    collapsedFolders.Remove(id);
                SelectTopic(topic);
            }
        };
        var addFolder = ButtonFor("", ControlHeight);
        addFolder.Margin = Padding.Empty;
        addFolder.Glyph = "\uE8F4";
        addFolder.AccessibleName = "新建文件夹";
        addFolder.Dock = DockStyle.Fill;
        hints.SetToolTip(addFolder, "新建文件夹");
        addFolder.Click += (_, _) => CreateFolder();
        create.Controls.Add(add, 0, 0);
        create.Controls.Add(addFolder, 1, 0);
        void FitCreateActions()
        {
            var fullLabels = create.ClientSize.Width >= create.LogicalToDeviceUnits(188);
            folderColumn.Width = fullLabels ? (create.ClientSize.Width - add.Margin.Right) / 2 :
                create.LogicalToDeviceUnits(ControlHeight);
            addFolder.Text = fullLabels ? "文件夹" : "";
        }
        create.SizeChanged += (_, _) => FitCreateActions();
        rail.Controls.Add(create, 0, 1);

        var search = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Margin = new Padding(0, 0, 0, 15), Padding = new Padding(9, 2, 6, 2), BackColor = Paper };
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var searchIcon = new Label { Text = "\uE721", Font = new Font("Segoe MDL2 Assets", 10), ForeColor = MutedInk,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
        topicSearch.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        topicSearch.BackColor = Paper;
        topicSearch.Margin = Padding.Empty;
        searchIcon.Click += (_, _) => topicSearch.Focus();
        search.Controls.Add(searchIcon, 0, 0);
        search.Controls.Add(topicSearch, 1, 0);
        RoundSurface(search, ControlRadius, SurfaceOutline, topicSearch);
        topicSearch.GotFocus += (_, _) => search.Invalidate();
        topicSearch.LostFocus += (_, _) => search.Invalidate();
        rail.Controls.Add(search, 0, 2);
        rail.Controls.Add(topicList, 0, 3);
        WireTopicTree();

        var foot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Margin = Padding.Empty, Padding = new Padding(0, ControlGap, 0, ControlGap) };
        foot.Paint += (_, args) =>
        {
            using var edge = new Pen(Hairline);
            args.Graphics.DrawLine(edge, 0, 0, foot.Width, 0);
        };
        var history = ButtonFor("历史对话", 108);
        history.Glyph = "\uE81C";
        history.Click += (_, _) => ShowHistory();
        archiveButton.Glyph = "\uE7B8";
        archiveButton.Click += (_, _) =>
        {
            if (busy)
                return;
            viewingArchive = !viewingArchive;
            topicSearch.Clear();
            RefreshTopicList();
        };
        var settingsButton = ButtonFor("设置", 64);
        settingsButton.Glyph = "\uE713";
        settingsButton.Click += (_, _) => ShowSettings();
        foreach (var button in new[] { history, archiveButton, settingsButton })
        {
            foot.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlHeight));
            button.AlignStart = true;
            button.Dock = DockStyle.Fill;
            button.Margin = Padding.Empty;
            button.BackColor = SidebarPaper;
            button.ForeColor = MutedInk;
            foot.Controls.Add(button);
        }
        rail.Controls.Add(foot, 0, 4);
        return rail;
    }

    private void WireTopicTree()
    {
        topicList.AccessibleName = "话题和文件夹";
        topicSearch.AccessibleName = "搜索话题";
        hints.SetToolTip(topicSearch, "按话题或文件夹名称搜索");
        topicSearch.TextChanged += (_, _) => RefreshTopicList();
        topicList.AfterSelect += (_, args) =>
        {
            if (!rebuildingTopics && !busy && args.Node?.Tag is Topic topic)
                SelectTopic(topic, refreshSidebar: false);
        };
        topicList.AfterExpand += (_, args) =>
        {
            if (!rebuildingTopics && args.Node?.Tag is SidebarGroup { Folder: { } folder })
                collapsedFolders.Remove(folder.Id);
        };
        topicList.AfterCollapse += (_, args) =>
        {
            if (!rebuildingTopics && args.Node?.Tag is SidebarGroup { Folder: { } folder })
                collapsedFolders.Add(folder.Id);
        };
        topicList.DrawNode += DrawTopicNode;
        topicList.MouseMove += (_, args) => Hover(RowAt(args.Y));
        topicList.MouseLeave += (_, _) => Hover(null);
        topicList.MouseUp += TopicMouseUp;
        topicList.KeyDown += (_, args) =>
        {
            if (busy || topicList.SelectedNode is not { } node)
                return;
            if (args.KeyCode == Keys.Apps || args.Shift && args.KeyCode == Keys.F10)
            {
                ShowTopicMenu(node, new Point(node.Bounds.Right, node.Bounds.Bottom));
                args.Handled = true;
            }
            else if (args.KeyCode == Keys.F2 && node.Tag is Topic topic && topicStorageAvailable)
            {
                RenameTopic(topic);
                args.Handled = true;
            }
        };
        topicList.ItemDrag += (_, args) =>
        {
            if (args.Button != MouseButtons.Left || busy || !topicStorageAvailable || viewingArchive ||
                args.Item is not TreeNode { Tag: Topic source })
                return;
            draggedTopic = source;
            try { topicList.DoDragDrop(new DataObject(TopicDragFormat, "topic"), DragDropEffects.Move); }
            finally { draggedTopic = null; SetDropTarget(null); }
        };
        topicList.DragEnter += UpdateTopicDrop;
        topicList.DragOver += UpdateTopicDrop;
        topicList.DragLeave += (_, _) => SetDropTarget(null);
        topicList.DragDrop += (_, _) =>
        {
            if (draggedTopic is { } topic && dropTarget is { } target && !busy)
                ChangeTopicPlacement(topic, target.FolderId, target.Pinned, target.Anchor, target.After);
            SetDropTarget(null);
        };
    }

    private Topic? FirstOpenTopic() => topics.FirstOrDefault(topic => topic.ArchivedAt is null && topic.Pinned) ??
        topics.FirstOrDefault(topic => topic.ArchivedAt is null);

    private void RefreshTopicList()
    {
        var filter = topicSearch.Text.Trim();
        var shown = topics.Where(topic => (topic.ArchivedAt is not null) == viewingArchive &&
            (topic.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
             settings.Folders.Any(folder => folder.Id == topic.FolderId &&
                folder.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)))).ToArray();
        rebuildingTopics = true;
        topicList.BeginUpdate();
        try
        {
            hoveredTopic = null;
            topicList.Nodes.Clear();
            archiveButton.Text = viewingArchive ? "返回话题" : "归档";
            archiveButton.BackColor = viewingArchive ? Accent : SoftButton;
            archiveButton.ForeColor = viewingArchive ? Color.White : RailColor;
            topicSearch.PlaceholderText = viewingArchive ? "搜索归档" : "搜索话题";
            TreeNode? current = null;

            void Group(string name, SidebarGroup group, IEnumerable<Topic> entries, bool expand = true)
            {
                var header = new TreeNode(name) { Tag = group };
                topicList.Nodes.Add(header);
                foreach (var topic in entries)
                {
                    var row = new TreeNode(topic.Name) { Tag = topic, ToolTipText = topic.Name };
                    header.Nodes.Add(row);
                    if (topic == activeTopic)
                        current = row;
                }
                if (expand)
                    header.Expand();
            }

            if (viewingArchive)
            {
                Group("已归档", new(false, null), shown.OrderByDescending(topic => topic.ArchivedAt));
                if (shown.Length == 0)
                    topicList.Nodes.Add(new TreeNode(filter.Length == 0 ? "暂无归档话题" : "没有匹配的话题"));
            }
            else
            {
                var pinned = shown.Where(topic => topic.Pinned).ToArray();
                if (pinned.Length > 0 || filter.Length == 0)
                    Group("置顶", new(true, null), pinned);
                foreach (var folder in settings.Folders)
                {
                    var children = shown.Where(topic => !topic.Pinned && topic.FolderId == folder.Id).ToArray();
                    if (filter.Length == 0 || children.Length > 0 ||
                        folder.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                        Group(folder.Name, new(false, folder), children, filter.Length > 0 || !collapsedFolders.Contains(folder.Id));
                }
                var unsorted = shown.Where(topic => !topic.Pinned && settings.Folders.All(folder => folder.Id != topic.FolderId)).ToArray();
                if (unsorted.Length > 0 || filter.Length == 0)
                    Group("未分组", new(false, null), unsorted);
                if (topicList.Nodes.Count == 0)
                    topicList.Nodes.Add(new TreeNode("没有匹配的话题"));
            }
            if (current is not null)
                topicList.SelectedNode = current;
        }
        finally
        {
            topicList.EndUpdate();
            rebuildingTopics = false;
        }
    }

    private void Hover(TreeNode? node)
    {
        if (node == hoveredTopic)
            return;
        hoveredTopic = node;
        topicList.Invalidate();
    }

    private TreeNode? RowAt(int y)
    {
        for (var node = topicList.TopNode; node is not null && node.Bounds.Top <= y; node = node.NextVisibleNode)
            if (node.Bounds.Bottom > y)
                return node;
        return null;
    }

    private void DrawTopicNode(object? sender, DrawTreeNodeEventArgs args)
    {
        if (args.Node is not { } node)
            return;
        var graphics = args.Graphics;
        var row = new Rectangle(1, args.Bounds.Y + 1, topicList.ClientSize.Width - 2, args.Bounds.Height - 2);
        if (row.Width <= 0 || row.Height <= 0)
            return;
        var chosen = node.Tag is Topic topic && topic == activeTopic;
        var hovered = node == hoveredTopic;
        var into = dropTarget is { Anchor: null } && dropTarget.Row == node;
        using var background = new SolidBrush(chosen || into ? SelectionFill :
            hovered ? HoverFill : SidebarPaper);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (chosen || into || hovered)
        {
            using var shape = RoundedPath(row, LogicalToDeviceUnits(ControlRadius));
            graphics.FillPath(background, shape);
        }

        var start = 10 + node.Level * 17;
        var y = row.Y + row.Height / 2;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var ink = chosen ? AccentInk : MutedInk;
        if (chosen)
        {
            using var marker = new SolidBrush(Accent);
            var barHeight = Math.Max(4, row.Height - LogicalToDeviceUnits(16));
            graphics.FillRectangle(marker, row.Left + 1, y - barHeight / 2, LogicalToDeviceUnits(3), barHeight);
        }
        using var pen = new Pen(ink, 1.25f);
        if (node.Tag is SidebarGroup group)
        {
            if (node.Nodes.Count > 0)
            {
                if (node.IsExpanded)
                    graphics.DrawLines(pen, new Point[] { new(start, y - 3), new(start + 4, y + 1), new(start + 8, y - 3) });
                else
                    graphics.DrawLines(pen, new Point[] { new(start + 1, y - 4), new(start + 5, y), new(start + 1, y + 4) });
            }
            start += 14;
            if (group.Pinned)
                graphics.DrawLines(pen, new Point[] { new(start + 2, y - 5), new(start + 10, y - 5),
                    new(start + 8, y), new(start + 12, y + 2), new(start + 1, y + 2), new(start + 5, y), new(start + 5, y + 7) });
            else
                graphics.DrawLines(pen, new Point[] { new(start, y + 5), new(start, y - 5), new(start + 5, y - 5),
                    new(start + 7, y - 3), new(start + 13, y - 3), new(start + 13, y + 5), new(start, y + 5) });
        }
        else if (node.Tag is Topic)
            graphics.DrawLines(pen, new Point[] { new(start + 2, y + 4), new(start + 2, y - 6), new(start + 14, y - 6),
                new(start + 14, y + 2), new(start + 6, y + 2), new(start + 2, y + 6), new(start + 2, y + 4) });

        var textX = node.Tag is null ? start : start + 21;
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(graphics, node.Text, Font, new Rectangle(textX, row.Y,
            Math.Max(0, row.Width - textX - (hovered ? 30 : 5)), row.Height), chosen ? AccentInk : RailColor, flags);
        if (hovered && node.Tag is Topic or SidebarGroup { Folder: not null })
            TextRenderer.DrawText(graphics, "⋯", Font, new Rectangle(row.Right - 27, row.Y, 24, row.Height),
                RailColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        if (dropTarget is { Anchor: not null } cue && cue.Row == node)
        {
            using var cursor = new Pen(Accent, 2);
            var line = cue.After ? row.Bottom - 1 : row.Y + 1;
            graphics.DrawLine(cursor, row.Left + 13, line, row.Right - 8, line);
        }
    }

    private void TopicMouseUp(object? sender, MouseEventArgs args)
    {
        if (busy || RowAt(args.Y) is not { } node)
            return;
        if (args.Button == MouseButtons.Right || args.Button == MouseButtons.Left && args.X > topicList.ClientSize.Width - 29)
            ShowTopicMenu(node, args.Location);
        else if (args.Button == MouseButtons.Left && node.Tag is SidebarGroup)
        {
            topicList.SelectedNode = node;
            if (args.X < 44)
                node.Toggle();
        }
        else if (args.Button == MouseButtons.Left && node.Tag is Topic topic)
        {
            topicList.SelectedNode = node;
            if (topic == activeTopic && ready)
                foreach (var pane in panes.Where(pane => IsPlatformEnabled(pane.Service) && pane.Following is { Failed: true }))
                    RefreshPane(pane);
        }
    }

    private void CreateFolder()
    {
        if (busy || !settingsAvailable || AskTopicName(this, folder: true) is not { } name)
            return;

        var folder = new TopicFolder { Name = name };
        settings.Folders.Add(folder);
        if (!PersistWorkspaceSettings())
        {
            settings.Folders.Remove(folder);
            return;
        }
        viewingArchive = false;
        topicSearch.Clear();
        RefreshTopicList();
        topicList.SelectedNode = topicList.Nodes.Cast<TreeNode>().FirstOrDefault(
            node => node.Tag is SidebarGroup group && group.Folder == folder);
    }

    private void ShowTopicMenu(TreeNode node, Point position)
    {
        if (busy)
            return;
        var menu = CreateWorkspaceMenu();
        if (node.Tag is Topic topic && topicStorageAvailable)
        {
            menu.Items.Add(MenuCommand("改名", "\uE70F", (_, _) => RenameTopic(topic)));
            if (topic.ArchivedAt is not null)
                menu.Items.Add(MenuCommand("恢复话题", "\uE777", (_, _) => SetArchived(topic, false)));
            else
            {
                menu.Items.Add(MenuCommand(topic.Pinned ? "取消置顶" : "置顶", topic.Pinned ? "\uE77A" : "\uE718",
                    (_, _) => ChangeTopicPlacement(topic, topic.FolderId, !topic.Pinned)));
                var move = MenuCommand("移至", "\uE8DE");
                var folders = CreateWorkspaceMenu();
                move.DropDown = folders;
                menu.Disposed += (_, _) => folders.Dispose();
                folders.Items.Add(MenuCommand("未分组", "\uE8B7", (_, _) => ChangeTopicPlacement(topic, null, topic.Pinned)));
                foreach (var folder in settings.Folders)
                    folders.Items.Add(MenuCommand(folder.Name, "\uE8B7", (_, _) => ChangeTopicPlacement(topic, folder.Id, topic.Pinned)));
                menu.Items.Add(move);
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(MenuCommand("归档", "\uE7B8", (_, _) => SetArchived(topic, true)));
            }
        }
        else if (node.Tag is SidebarGroup { Folder: { } folder } && settingsAvailable)
            menu.Items.Add(MenuCommand("重命名文件夹", "\uE70F", (_, _) => RenameFolder(folder)));

        if (menu.Items.Count == 0)
        {
            menu.Dispose();
            return;
        }
        DisposeMenuAfterClose(menu);
        menu.Show(topicList, position);
    }

    private void RenameTopic(Topic topic)
    {
        if (!topicStorageAvailable || AskTopicName(this, topic.Name) is not { } name || name == topic.Name)
            return;
        SetTopicName(topic, name);
    }

    private void SetTopicName(Topic topic, string name)
    {
        var original = topic.Name;
        topic.Name = name;
        if (!PersistTopics())
            topic.Name = original;
        else
        {
            if (activeTopic == topic)
                UpdateTopicHeading();
            RefreshTopicList();
        }
    }

    private void RenameFolder(TopicFolder folder)
    {
        if (AskTopicName(this, folder.Name, folder: true) is not { } name || name == folder.Name)
            return;
        var original = folder.Name;
        folder.Name = name;
        if (!PersistWorkspaceSettings())
            folder.Name = original;
        else
        {
            UpdateTopicHeading();
            RefreshTopicList();
        }
    }

    private void SetArchived(Topic topic, bool archived)
    {
        var original = topic.ArchivedAt;
        topic.ArchivedAt = archived ? DateTimeOffset.UtcNow : null;
        if (!PersistTopics())
        {
            topic.ArchivedAt = original;
            return;
        }
        if (archived)
        {
            if (activeTopic == topic)
                SelectTopic(FirstOpenTopic());
            else
                RefreshTopicList();
            notice.Text = $"「{topic.Name}」已归档。";
        }
        else
        {
            viewingArchive = false;
            topicSearch.Clear();
            if (topic.FolderId is Guid id)
                collapsedFolders.Remove(id);
            SelectTopic(topic);
            notice.Text = $"已恢复「{topic.Name}」。";
        }
    }

    private void UpdateTopicDrop(object? sender, DragEventArgs args)
    {
        var point = topicList.PointToClient(new Point(args.X, args.Y));
        var row = RowAt(point.Y);
        if (busy || draggedTopic is null || args.Data?.GetDataPresent(TopicDragFormat) != true || row is null)
        {
            args.Effect = DragDropEffects.None;
            SetDropTarget(null);
            return;
        }

        if (Environment.TickCount64 - lastDragScroll > 130)
        {
            var top = topicList.TopNode;
            if (point.Y < 17 && top?.PrevVisibleNode is { } previous)
                topicList.TopNode = previous;
            else if (point.Y > topicList.Height - 17 && top?.NextVisibleNode is { } next)
                topicList.TopNode = next;
            lastDragScroll = Environment.TickCount64;
            row = RowAt(point.Y) ?? row;
        }

        var target = row.Tag switch
        {
            SidebarGroup group => new TopicDrop(row, group.Pinned ? draggedTopic.FolderId : group.Folder?.Id, group.Pinned, null, false),
            Topic anchor when anchor != draggedTopic =>
                new TopicDrop(row, anchor.Pinned ? draggedTopic.FolderId : anchor.FolderId, anchor.Pinned,
                    anchor, point.Y > row.Bounds.Top + row.Bounds.Height / 2),
            _ => null
        };
        args.Effect = target is null ? DragDropEffects.None : DragDropEffects.Move;
        SetDropTarget(target);
    }

    private void SetDropTarget(TopicDrop? value)
    {
        if (value == dropTarget)
            return;
        dropTarget = value;
        topicList.Invalidate();
    }

    private void ChangeTopicPlacement(Topic topic, Guid? folderId, bool pinned, Topic? anchor = null, bool after = false)
    {
        var previous = topics.ToList();
        var previousFolder = topic.FolderId;
        var previousPin = topic.Pinned;
        TopicOrdering.Move(topics, topic, folderId, pinned, anchor, after);
        if (!PersistTopics())
        {
            topic.FolderId = previousFolder;
            topic.Pinned = previousPin;
            topics.Clear();
            topics.AddRange(previous);
            return;
        }
        if (folderId is Guid id)
            collapsedFolders.Remove(id);
        UpdateTopicHeading();
        RefreshTopicList();
    }
}

