namespace OsuSync.Core;

public static class CollectionMerge
{
    /// <summary>
    /// Three-way merge of one same-named collection. Additions on either side copy to the other.
    /// A removal only propagates if the tool put that entry on the other side; entries the user added there stay.
    /// Mutates <paramref name="st"/> and returns the new contents of each side.
    /// </summary>
    public static (HashSet<string> Lazer, HashSet<string> Stable) Merge(CollectionState st, IReadOnlySet<string> lazer, IReadOnlySet<string> stable)
    {
        var newL = new HashSet<string>(lazer);
        var newS = new HashSet<string>(stable);

        foreach (string x in lazer)
            if (!st.Base.Contains(x) && newS.Add(x)) st.AddedToStable.Add(x);
        foreach (string x in stable)
            if (!st.Base.Contains(x) && newL.Add(x)) st.AddedToLazer.Add(x);

        foreach (string x in st.Base)
        {
            if (!lazer.Contains(x) && st.AddedToStable.Remove(x)) newS.Remove(x);
            if (!stable.Contains(x) && st.AddedToLazer.Remove(x)) newL.Remove(x);
        }

        // The user removed a tool-added entry themselves: it's theirs to manage now.
        st.AddedToStable.IntersectWith(newS);
        st.AddedToLazer.IntersectWith(newL);

        st.Base = new HashSet<string>(newL);
        st.Base.UnionWith(newS);
        return (newL, newS);
    }
}
