namespace CoreSpec.Host;

// A warm page can come back and be hidden again. A page or PID alone does
// not identify the close gesture that a tray item belongs to. STA only.
internal sealed class ConsoleSuspension
{
    private readonly TaskCompletionSource _acknowledged = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal bool? HasEdits { get; private set; }
    internal bool? PageHidden { get; private set; }
    internal bool? SuspendAccepted { get; set; }
    internal bool AwaitingRuntime { get; set; }
    internal bool ShouldResume => SuspendAccepted == true || AwaitingRuntime;
    internal Task Acknowledged => _acknowledged.Task;
    internal bool NeedsConfirmation => HasEdits != false;

    // A preference update received after hiding is not consent to destroy
    // this draft. A future close will ask about the new renderer setting.
    internal bool CanReuse(bool sameAcceleration) => sameAcceleration || NeedsConfirmation;

    internal void Acknowledge(string? id, bool? hasEdits, bool? hidden = null)
    {
        if (Id != id || hasEdits == null || PageHidden == true) return;
        // A second report can confirm visibility, not discard a previous draft.
        HasEdits = HasEdits == true || hasEdits.Value;
        PageHidden = hidden;
        if (hidden == true) _acknowledged.TrySetResult();
    }

    internal bool CanRelease(ConsoleSuspension? current, bool discardEdits) =>
        ReferenceEquals(this, current) && (discardEdits || !NeedsConfirmation);

    // Refresh only these two tray gestures on menu opening. Creating the
    // submenu does not resume a suspended page or grant consent for a later one.
    internal static ToolStripMenuItem DepartureItem(string label, Action<ConsoleSuspension?> act)
    {
        var item = new ToolStripMenuItem(label);
        item.Click += (_, _) => { if (item.Tag == null) act(null); };
        return item;
    }

    internal static void BindDeparture(ToolStripMenuItem item, ConsoleSuspension? page,
        string confirmLabel, Action<ConsoleSuspension?> act)
    {
        // In WinForms 6 Dispose removes the item and marks it disposed only
        // while it still has an Owner. HasDropDownItems tests visibility.
        (item.Tag as ToolStripMenuItem)?.Dispose();
        item.Tag = null;
        if (page?.NeedsConfirmation != true) return;
        var child = new ToolStripMenuItem(confirmLabel, null, (_, _) => act(page));
        item.Tag = child;
        item.DropDownItems.Add(child);
    }

    internal ToolStripMenuItem CreateMenuItem(Func<bool, Task> release, Action<Exception> failed)
    {
        var item = new ToolStripMenuItem("释放已收起的主控台")
        {
            ToolTipText = "只释放这次保留的界面，不改设置。核鉴继续在托盘运行。"
        };
        bool confirm = NeedsConfirmation;
        var action = item;
        if (confirm)
        {
            action = new ToolStripMenuItem("释放并舍弃未提交的编辑");
            item.DropDownItems.Add(action);
        }
        action.Click += async (_, _) =>
        {
            try { await release(confirm); }
            catch (Exception ex) { failed(ex); }
        };
        return item;
    }
}
