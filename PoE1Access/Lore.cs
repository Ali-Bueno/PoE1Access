using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;

namespace PoE1Access;

// Lore (asked for 1 Dec 2026): diaries, letters and other pieces of story you can read were
// listed under Characters, as the game makes them talkable like an NPC. They have a scanner kind
// of their own, Lore, stay listed after you read them, and a sound of their own (a page turning
// and a gentle bell) instead of an NPC's tap. Found by the word "Lore" in the object's path in
// the game's files, or by a reading word in its name. Every talkable thing's name and path is
// logged once per area ("Talkable: ..."), so a piece of lore the words miss can be found.
internal sealed partial class Navigator
{
    private static readonly string[] LoreNameWords =
        { "diary", "journal", "letter", "note", "notes", "memoir", "inscription", "tablet", "page", "book", "tome", "scroll", "log", "record", "writings", "entry" };
    private static readonly Dictionary<long, bool> _loreCache = new Dictionary<long, bool>();
    private static readonly HashSet<string> _talkableLogged = new HashSet<string>();

    public static bool IsLore(Entity e)
    {
        long key = Try(() => e.Address ^ ((long)e.Id << 48), 0L);
        lock (_loreCache)
            if (_loreCache.TryGetValue(key, out bool known)) return known;
        string path = Try(() => e.Path, "") ?? "";
        string name = Try(() => e.RenderName, "") ?? "";
        if (path.Length == 0) return false;
        bool lore = path.IndexOf("lore", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.Split(' ', '\'', ',', '-').Any(w => LoreNameWords.Contains(w.ToLowerInvariant()));
        lock (_loreCache)
        {
            if (_loreCache.Count > 2000) _loreCache.Clear();
            _loreCache[key] = lore;
            if (_talkableLogged.Count > 500) _talkableLogged.Clear();
            if (_talkableLogged.Add(name + "|" + path)) PluginLog.Write("Talkable: " + name + " [" + path + "]" + (lore ? " - lore" : ""));
        }
        return lore;
    }
}
