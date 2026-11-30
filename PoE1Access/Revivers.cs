using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Enums;
using static PoE1Access.Loc;

namespace PoE1Access;

// Revivers (asked for 1 Dec 2026): monsters that raise the dead, like those in the prison, which
// keep running away and bringing the pack back. A monster is a reviver when one of its skills
// raises, revives or resurrects (by the skill's own name in the game's files). Then:
//   - it is named "reviver" as it comes into view, in the scanner and when targeted;
//   - it has a sound of its own (a hollow rising two-note call), always among the enemies heard,
//     first after a boss, and heard behind walls too, as a sighted player sees it there;
//   - "reviving" is said, from its side, the moment it starts to raise the dead;
//   - once seen on screen, it stays in the scanner's Enemies for 30 seconds after it runs out of
//     view, at the place you last saw it ("Brittle Cleric, reviver, last seen").
// Each monster kind's skills are logged once per area ("Monster skills: ..."), so a reviver the
// words miss can be found.
internal sealed partial class Navigator
{
    // Static, as Describe is: set with ReviverAlerts.
    public static bool ReviversNamed = true;
    private bool _reviverAlerts = true;
    public bool ReviverAlerts { get => _reviverAlerts; set { _reviverAlerts = value; ReviversNamed = value; } }

    private static readonly string[] RaiseWords = { "raise", "reviv", "resurrect" };
    private static readonly Dictionary<string, bool> _reviverKinds = new Dictionary<string, bool>();
    private readonly HashSet<string> _skillsLogged = new HashSet<string>();
    private long _skillsLoggedArea;
    private readonly Dictionary<long, ushort> _reviverAction = new Dictionary<long, ushort>();
    private readonly Dictionary<long, (Vector2 Pos, string Label, long Ms)> _reviverSeen = new Dictionary<long, (Vector2, string, long)>();
    private long _lastReviveSaidMs;

    private static IEnumerable<string> SkillNames(Entity e)
    {
        var actor = Try(() => e.GetComponent<Actor>(), null);
        var skills = actor != null ? Try(() => actor.ActorSkills, null) : null;
        if (skills == null) return Enumerable.Empty<string>();
        var names = new List<string>();
        foreach (var s in skills)
        {
            string n = Try(() => s.InternalName, "") ?? "";
            if (n.Length == 0) n = Try(() => s.Name, "") ?? "";
            if (n.Length > 0) names.Add(n);
        }
        return names;
    }

    private static bool IsRaiseSkill(string name) =>
        RaiseWords.Any(w => name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

    /// <summary>Whether this monster raises the dead (by its kind, remembered once known).</summary>
    public static bool IsReviver(Entity e)
    {
        string path = Try(() => e.Path, "") ?? "";
        if (path.Length == 0) return false;
        lock (_reviverKinds)
        {
            if (_reviverKinds.TryGetValue(path, out bool known)) return known;
        }
        var names = SkillNames(e).ToList();
        if (names.Count == 0) return false;   // skills not read yet: ask again later
        bool reviver = names.Any(IsRaiseSkill);
        lock (_reviverKinds) _reviverKinds[path] = reviver;
        return reviver;
    }

    private void TickRevivers(List<(Entity E, long Id, Vector2 G, float Dist, MonsterRarity Rarity)> near, Vector2 p, long now)
    {
        long area = Try(() => (long)_gc.Area.CurrentArea.Hash, 0L);
        if (area != _skillsLoggedArea)
        {
            _skillsLoggedArea = area;
            _skillsLogged.Clear();
            _reviverAction.Clear();
            _reviverSeen.Clear();
        }

        foreach (var (e, id, g, dist, rarity) in near)
        {
            // Each monster kind's skills, once per area, to find revivers the words miss.
            string kind = NameOf(e, null);
            if (_skillsLogged.Add(kind))
            {
                var names = SkillNames(e).ToList();
                if (names.Count > 0) PluginLog.Write("Monster skills: " + kind + " [" + Try(() => e.Path, "") + "]: " + string.Join(", ", names));
                else _skillsLogged.Remove(kind);
            }
            if (!ReviverAlerts || !IsReviver(e)) continue;

            if (OnScreen(e)) _reviverSeen[id] = (g, Describe(e, null), now);

            // Starting to raise the dead: said once per action, from its side.
            var actor = Try(() => e.GetComponent<Actor>(), null);
            if (actor == null) continue;
            bool usingAbility = Try(() => (actor.Action & ActionFlags.UsingAbility) != 0, false);
            ushort actionId = usingAbility ? Try(() => (ushort)actor.ActionId, (ushort)0) : (ushort)0;
            _reviverAction.TryGetValue(id, out ushort last);
            _reviverAction[id] = actionId;
            if (!usingAbility || actionId == last) continue;
            string skill = Try(() => actor.CurrentAction?.Skill?.InternalName, "") ?? "";
            if (!IsRaiseSkill(skill)) continue;
            PluginLog.Write("Reviving: " + kind + " " + skill + " at " + dist.ToString("0") + " cells");
            float pan = SidePan(p, g);
            _audio.Play("reviver:" + pan + ":1", () => Synth.ReviverCall(pan, 1f), (EnemyVolume?.Invoke() ?? 0.7f) * 1.2f);
            if (now - _lastReviveSaidMs > 1500)
            {
                _lastReviveSaidMs = now;
                string dir = dist < 2.5f ? T("here", "aquí") : DirName(ScreenDir(p, g));
                Tell(PoE1Access.News.EnemyNames, T($"{kind} reviving, {dir}", $"{kind} resucitando, {dir}"), true, true);
            }
        }

        // Forget revivers that died or were last seen long ago.
        foreach (long id in _reviverSeen.Where(kv => now - kv.Value.Ms > 30000).Select(kv => kv.Key).ToList())
            _reviverSeen.Remove(id);
        if (_reviverAction.Count > 200) _reviverAction.Clear();
    }

    /// <summary>The scanner's Enemies: revivers you saw that have run out of view, at the place
    /// you last saw them.</summary>
    private IEnumerable<ScanItem> ReviversOutOfView(HashSet<long> listed)
    {
        foreach (var kv in _reviverSeen)
        {
            if (listed.Contains(kv.Key)) continue;
            Entity e = Entities().FirstOrDefault(x => Try(() => (long)x.Id, 0L) == kv.Key);
            if (e != null && !Try(() => e.IsAlive, true)) continue;
            yield return new ScanItem { Pos = kv.Value.Pos, Label = kv.Value.Label + T(", last seen", ", visto por última vez"), Cat = Cat.Enemies };
        }
    }
}
