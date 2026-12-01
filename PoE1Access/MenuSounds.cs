using System;
using System.Linq;

namespace PoE1Access;

// Menu sounds (asked for 1 Dec 2026): the game's own menu sounds are inconsistent, so the mod
// plays two of its own while a window or menu is open:
//   - a soft tick each time the selection moves to something new (whatever reads it: the focus
//     reader, the Trade Market, the hover reader, dialogue options, empty equipment slots);
//   - a dull bump when a direction is pressed (D-pad, or the left stick pushed past the middle)
//     and nothing moves within a third of a second: the edge of a list, or a wall in a grid.
// Not with the passive tree or Atlas open (the D-pad drives their finders there), nor in the
// mod's own settings menu. Setting "Menu sounds" (Sounds on or off).
public partial class PoE1AccessCore
{
    private long _menuPressMs = -1, _menuMovedMs;
    private bool _menuStickOut;

    /// <summary>The selection moved to something new: the tick.</summary>
    private void MenuMoved()
    {
        _menuMovedMs = _clock.ElapsedMilliseconds;
        if (!Settings.MenuSounds.Value || _audio == null) return;
        _audio.Play("menu:move", Synth.MenuMove, 0.55f);
    }

    private void PollMenuSounds(long now, bool uiBusy)
    {
        if (!Settings.MenuSounds.Value || _audio == null || !Settings.ControllerCommands.Value) return;
        bool window = _escWasOpen || (_openPanels != null && _openPanels.Count > 0) || _marketIn;
        bool finder = _openPanels != null && (_openPanels.Any(t => IsGameWord(t, PassivesTitle)) || Try(AtlasOpen, false));
        if (!window || finder || MenuOpen) { _menuPressMs = -1; _menuStickOut = Try(() => _pad.LeftStick.Length() > 0.6f, false); return; }

        bool stickOut = Try(() => _pad.LeftStick.Length() > 0.6f, false);
        bool pressed = Try(() => _pad.DPadPressed, 0) != 0 || (stickOut && !_menuStickOut);
        _menuStickOut = stickOut;
        if (pressed && _menuPressMs < 0) _menuPressMs = now;

        if (_menuPressMs >= 0 && now - _menuPressMs > 350)
        {
            if (_menuMovedMs < _menuPressMs)
            {
                PluginLog.Write("Menu edge: nothing moved");
                _audio.Play("menu:edge", Synth.MenuEdge, 0.6f);
            }
            _menuPressMs = -1;
        }
    }
}
