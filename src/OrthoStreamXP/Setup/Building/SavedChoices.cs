namespace OrthoStreamXP.Setup;

/// <summary>A page's choices as they are now, saved at every change; shared by the parts of the page that each change some of them.</summary>
internal sealed class SavedChoices<T>(ChoicesStore<T> store) where T : class, new()
{
    public T Current { get; private set; } = store.Load();

    /// <summary>Takes the changed choices and saves them; false when nothing changed.</summary>
    public bool Change(Func<T, T> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        T changed = change(Current);
        if (EqualityComparer<T>.Default.Equals(changed, Current)) return false;
        Current = changed;
        store.Save(changed);
        return true;
    }
}
