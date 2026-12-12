using System;
using System.Collections.Generic;
using System.Text;
using QuadrillionCarrots.UI;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace CarrotCoop;

/// <summary>Main-menu CO-OP button and lobby: Steam join codes and discovered Radmin games.</summary>
internal static class LobbyMenu
{
    private static MenuScreen _menu;
    private static Button _button;
    private static bool _open, _typing, _buttonFailed;
    private static int _row, _openedFrame;
    private static double _nextLook, _nextDraw;
    private static string _drawn = "";
    private static readonly StringBuilder Code = new();
    private static readonly List<char> Typed = new();
    private static readonly object TypedLock = new();
    private static List<(ulong Id, string Name)> _friends = new();
    private static double _friendsAt = -10;
    private static Keyboard _hooked;
    private static Il2CppSystem.Action<char> _onText;

    internal static bool IsOpen => _open;
    private static bool InWorld => Time.frameCount - PlayerUpdatePatch.LastFrame <= 2;

    internal static void Tick()
    {
        if (Plugin.Net == null) return;
        if (InWorld) { if (_open) Close(); return; }
        if (Peer.Now >= _nextLook)
        {
            _nextLook = Peer.Now + 0.5;
            _menu = Object.FindObjectOfType<MenuScreen>();
            if (_menu != null && !_menu.isActiveAndEnabled) _menu = null;
            if (_menu != null && _button == null) CreateButton();
        }
        if (!_open)
        {
            if (_button != null && _button.isActiveAndEnabled && _button.interactable && Clicked(_button)) Open();
            return;
        }
        var keyboard = Keyboard.current;
        if (keyboard == null) return;
        if (Keys.PressedRaw(keyboard[Key.Escape])) { Close(); return; }
        if (_typing) TypeCode(keyboard);
        else Navigate(keyboard);
        if (Peer.Now >= _nextDraw) { _nextDraw = Peer.Now + 0.25; Draw(); }
    }

    private static bool Clicked(Selectable button)
    {
        var mouse = Mouse.current;
        var events = UnityEngine.EventSystems.EventSystem.current;
        if (mouse == null || events == null || !Keys.PressedRaw(mouse.leftButton)) return false;
        var data = new UnityEngine.EventSystems.PointerEventData(events) { position = mouse.position.value };
        var hits = new Il2CppSystem.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
        events.RaycastAll(data, hits);
        foreach (var hit in hits)
            if (hit.gameObject == button.gameObject || hit.gameObject.transform.IsChildOf(button.transform)) return true;
        return false;
    }

    private static void CreateButton()
    {
        if (_buttonFailed) return;
        try
        {
            var template = _menu._continue;
            _button = Object.Instantiate(template, template.transform.parent);
            _button.name = "CarrotCoop Lobby Button";
            _button.onClick.RemoveAllListeners();
            var label = _button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null) label.text = "CO-OP";
            Plugin.Logger.LogInfo("CO-OP button created in the main menu.");
        }
        catch (Exception e)
        {
            _buttonFailed = true;
            Plugin.Logger.LogError($"Couldn't create the CO-OP menu button: {e}");
        }
    }

    private static void Open()
    {
        _open = true;
        _row = 0;
        _openedFrame = Time.frameCount;
        _nextDraw = 0;
        Hud.SetPrompt(null);
        Plugin.Logger.LogInfo("CO-OP lobby opened.");
    }

    private static void Close()
    {
        _open = false;
        StopTyping();
        HudView.SetPanel("");
        _drawn = "";
    }

    private static List<(string Text, Action Do)> Rows()
    {
        var rows = new List<(string, Action)>();
        if (Plugin.Net is SteamPeer steam)
        {
            string code = steam.JoinCode;
            if (code.Length > 0)
                rows.Add(($"Your lobby code: {code} (Enter to copy)", (Action)(() =>
                {
                    GUIUtility.systemCopyBuffer = code;
                    Hud.Show("Lobby code copied. Send it to your friend.");
                })));
            else rows.Add(("Steam is starting...", (Action)null));
            rows.Add(($"Join by code: {Code} (Enter to edit)", (Action)StartTyping));
            if (Peer.Now - _friendsAt > 3)
            {
                _friendsAt = Peer.Now;
                _friends = steam.OnlineFriends(12);
            }
            if (_friends.Count == 0) rows.Add(("No friends online to invite", (Action)null));
            foreach (var friend in _friends)
            {
                ulong id = friend.Id;
                string name = friend.Name;
                rows.Add(($"Invite {name}", () =>
                {
                    bool sent = steam.Invite(id);
                    Hud.Show(sent ? $"Steam invite sent to {name}." : $"Steam didn't send the invite to {name}.", warn: !sent);
                }));
            }
        }
        else if (Plugin.Net is UdpPeer udp && udp.Auto)
        {
            if (udp.DiscoveredHosts.Count == 0) rows.Add(("Searching for Radmin/LAN games...", (Action)null));
            foreach (var host in udp.DiscoveredHosts)
            {
                var endpoint = host.EndPoint;
                rows.Add(($"Join {host.Name} [{endpoint.Address}] {host.PingMs} ms, {host.Players}/{host.MaxPlayers} players, v{host.Version}",
                    () => { if (udp.JoinFriend(endpoint)) StartGame(); }));
            }
        }
        rows.Add(("Close", Close));
        return rows;
    }

    private static void Navigate(Keyboard keyboard)
    {
        var rows = Rows();
        _row = Math.Clamp(_row, 0, Math.Max(0, rows.Count - 1));
        if (Keys.Pressed(keyboard[Key.DownArrow]) && rows.Count > 0) { _row = (_row + 1) % rows.Count; _nextDraw = 0; }
        if (Keys.Pressed(keyboard[Key.UpArrow]) && rows.Count > 0) { _row = (_row + rows.Count - 1) % rows.Count; _nextDraw = 0; }
        if (Time.frameCount != _openedFrame && (Keys.PressedRaw(keyboard[Key.Enter]) || Keys.PressedRaw(keyboard[Key.NumpadEnter])) && rows.Count > 0)
        {
            rows[_row].Do?.Invoke();
            _nextDraw = 0;
        }
    }

    private static void StartTyping()
    {
        if (Plugin.Net is not SteamPeer) return;
        _typing = true;
        _openedFrame = Time.frameCount;
        Code.Clear();
        lock (TypedLock) Typed.Clear();
        var keyboard = Keyboard.current;
        if (_hooked == null || _hooked.Pointer != keyboard.Pointer)
        {
            Unhook();
            _onText ??= (Il2CppSystem.Action<char>)new Action<char>(c => { lock (TypedLock) if (Typed.Count < 64) Typed.Add(c); });
            keyboard.add_onTextInput(_onText);
            _hooked = keyboard;
        }
        Keys.Suppressed = true;
        _nextDraw = 0;
    }

    private static void TypeCode(Keyboard keyboard)
    {
        lock (TypedLock)
        {
            foreach (char c in Typed)
            {
                if (c == '\b') { if (Code.Length > 0) Code.Length--; }
                else if (c >= ' ' && c != '\u007f' && Code.Length < 24) Code.Append(c);
            }
            Typed.Clear();
        }
        if (Keys.PressedRaw(keyboard[Key.Backspace]) && Code.Length > 0) Code.Length--;
        if (Time.frameCount != _openedFrame && (Keys.PressedRaw(keyboard[Key.Enter]) || Keys.PressedRaw(keyboard[Key.NumpadEnter])))
        {
            if (Plugin.Net is SteamPeer steam && steam.JoinByCode(Code.ToString())) StartGame();
            else Hud.Show("Invalid lobby code. It should look like QCS-XXXX-XXXX-XXXX-XXXX.", warn: true);
            StopTyping();
        }
    }

    private static void StopTyping()
    {
        _typing = false;
        Keys.Suppressed = false;
        Unhook();
    }

    private static void Unhook()
    {
        if (_hooked != null && _onText != null)
            try { if (!_hooked.WasCollected) _hooked.remove_onTextInput(_onText); } catch { }
        _hooked = null;
    }

    private static void StartGame()
    {
        var cont = _menu._continue;
        bool canContinue = cont != null && cont.gameObject.activeInHierarchy && cont.interactable;
        Close();
        if (canContinue) _menu.OnContinueButton();
        else _menu.OnNewGameButton();
    }

    private static void Draw()
    {
        if (!HudView.Ready && !HudView.Build()) return;
        var rows = Rows();
        var sb = new StringBuilder();
        void Line(string text, string color) => sb.Append($"<mark=#000000D0 padding=\"16,16,6,6\"><color=#{color}>{text.Replace("<", "<​")}</color></mark>\n");
        Line("CO-OP LOBBY", "9BE37B");
        for (int i = 0; i < rows.Count; i++)
            Line((i == _row ? "> " : "   ") + rows[i].Text, i == _row ? "FFD966" : "FFFFFF");
        Line(_typing ? "Type the lobby code, Enter to join, Escape to close" : "Up/Down and Enter, Escape to close", "AAAAAA");
        var text = sb.ToString();
        if (text == _drawn) return;
        _drawn = text;
        HudView.SetPanel(text);
    }
}
