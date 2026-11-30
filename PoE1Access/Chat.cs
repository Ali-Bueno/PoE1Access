using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory;
using static PoE1Access.Loc;

namespace PoE1Access;

// What the characters say: the lines the game writes in the chat as they are voiced ("djain:
// Nunca vi um lugar como esse.", the character's own remark, seen 30 Nov 2026 in the chat at
// root/1/24/23/1/2/2), an NPC's or a boss's shout. Said when the speaker is your character or
// someone in the area (an NPC, a monster, another player), so the game's notices ("You have
// entered: The Twilight Strand", already said by the area description) and other channels
// (global '#', trade '$', party '%', guild '&', whispers '@') are left out. Taken from
// Poe2Access's ChatWatcher.
//
// Players who understand the game's language hear the voice, so the setting "Read what the
// characters say" is automatic by default: on unless the game is in English.
//
// The chat's lines are a sliding window (old lines drop off the top) whose elements the game
// rebuilds, so new lines are found from the text sequence: those after the longest overlap of
// the old tail with the new head. Lines there when the chat is first found are history.
public partial class PoE1AccessCore
{
    private static readonly char[] ChatChannelSigns = { '#', '$', '%', '&', '@' };
    private const int ChatFreshLines = 5;

    private Element _chatList;
    private List<string> _chatLines;
    private long _nextChatPollMs, _nextChatSearchMs;
    private readonly Dictionary<string, long> _chatSaidAt = new Dictionary<string, long>(StringComparer.Ordinal);
    private bool _chatFoundLogged;

    /// <summary>Whether the characters' lines are said: the setting, or (automatic) unless the game is in English.</summary>
    private bool ReadCharacterLines => Settings.ReadCharacterLines.Value switch
    {
        1 => true,
        2 => false,
        _ => Language != "en",
    };

    private string CharacterLinesWords(int v) => v switch
    {
        1 => T("on", "activado"),
        2 => T("off", "desactivado"),
        _ => T("automatic: on unless the game is in English", "automático: activado salvo con el juego en inglés"),
    };

    private void PollChat(long now)
    {
        if (now < _nextChatPollMs) return;
        _nextChatPollMs = now + 300;
        if (!ReadCharacterLines) { _chatLines = null; return; }

        if (_chatList == null || _chatList.Address == 0)
        {
            if (now < _nextChatSearchMs) return;
            _nextChatSearchMs = now + 5000;
            _chatList = FindChatList();
            _chatLines = null;
            if (_chatList == null) return;
        }

        List<string> current = ChatLineTexts(_chatList);
        if (current == null) { _chatList = null; return; }
        if (_chatLines == null)
        {
            _chatLines = current;   // what is there already is history
            if (!_chatFoundLogged)
            {
                _chatFoundLogged = true;
                PluginLog.Write("Chat: " + current.Count + " lines; last: " + (current.LastOrDefault() ?? "(none)"));
            }
            return;
        }
        var added = ChatNews(_chatLines, current);
        _chatLines = current;
        if (added.Count == 0) return;

        if (_chatSaidAt.Count > 200)
            foreach (string old in _chatSaidAt.Where(kv => now - kv.Value > 5000).Select(kv => kv.Key).ToList()) _chatSaidAt.Remove(old);
        HashSet<string> speakers = null;
        foreach (string line in added)
        {
            int colon = line.IndexOf(':');
            if (line.Length == 0 || Array.IndexOf(ChatChannelSigns, line[0]) >= 0 || colon <= 0) continue;
            string speaker = line.Substring(0, colon).Trim();
            speakers ??= Speakers();
            if (!speakers.Contains(speaker))
            {
                PluginLog.Write("Chat line not said (speaker not in the area): " + line);
                continue;
            }
            if (_chatSaidAt.TryGetValue(line, out long at) && now - at < 5000) continue;
            _chatSaidAt[line] = now;
            string text = line.Substring(colon + 1).Trim();
            if (text.Length > 0) Say(speaker + ": " + text, false);
        }
    }

    // Your character's name and the names of everyone and everything in the area.
    private HashSet<string> Speakers()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        string own = TutorialCharacter();
        if (own.Length > 0) names.Add(own);
        var list = Try(() => GameController.EntityListWrapper.OnlyValidEntities, null);
        if (list != null)
            foreach (var e in list)
            {
                string n = Try(() => e.RenderName, "") ?? "";
                if (n.Length > 0) names.Add(CleanText(n));
                string p = Try(() => e.GetComponent<ExileCore.PoEMemory.Components.Player>()?.PlayerName, "") ?? "";
                if (p.Length > 0) names.Add(p);
            }
        return names;
    }

    // The chat's message list: ExileApi's chat box when its children hold text, else the
    // element under the chat panel with the most lines of text.
    private Element FindChatList()
    {
        var ui = Try(() => GameController.IngameState.IngameUi, null);
        if (ui == null) return null;
        Element box = Try<Element>(() => ui.ChatBox, null);
        var lines = box == null ? null : ChatLineTexts(box);
        if (lines != null && lines.Count > 0) { PluginLog.Write("Chat list: ExileApi's chat box"); return box; }

        Element panel = Try<Element>(() => ui.ChatPanel, null);
        Element best = null;
        int bestCount = 0;
        void Walk(Element e, int depth)
        {
            if (e == null || e.Address == 0 || depth > 6) return;
            var kids = Kids(e);
            if (kids.Count > 300) return;
            int withText = kids.Count(k => CleanText(UiText.Text(Mem, k)).Length > 0);
            if (withText > bestCount) { bestCount = withText; best = e; }
            foreach (var k in kids) Walk(k, depth + 1);
        }
        if (panel != null) Walk(panel, 0);
        if (best != null) PluginLog.Write("Chat list: under the chat panel, " + bestCount + " lines");
        return best;
    }

    private List<string> ChatLineTexts(Element list)
    {
        var f = Fresh(list);
        var kids = f == null ? null : Try(() => f.Children, null);
        if (kids == null || kids.Count > 500) return null;
        var texts = new List<string>();
        foreach (var k in kids)
        {
            string t = CleanText(UiText.Text(Mem, k));
            if (t.Length == 0) t = CleanText(FirstText(k, 2, null));
            if (t.Length > 0) texts.Add(t);
        }
        return texts;
    }

    // The lines appended since the last reading; none when what came back does not line up
    // (the list rebuilt, the history shown), so old lines are never said as new.
    private static List<string> ChatNews(List<string> before, List<string> after)
    {
        var added = new List<string>();
        if (before.Count == 0)
        {
            if (after.Count <= ChatFreshLines) added.AddRange(after);
            return added;
        }
        for (int dropped = 0; dropped < before.Count; dropped++)
        {
            int overlap = before.Count - dropped;
            if (overlap > after.Count) continue;
            bool same = true;
            for (int i = 0; i < overlap && same; i++) same = before[dropped + i] == after[i];
            if (!same) continue;
            for (int i = overlap; i < after.Count; i++) added.Add(after[i]);
            break;
        }
        return added.Count > ChatFreshLines && added.Count > after.Count - added.Count ? new List<string>() : added;
    }
}
