using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using HarmonyLib;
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
    private static Button _button, _template;
    private static readonly Dictionary<Button, bool> OriginalButtonStates = new();
    private static GameObject _lobbyRoot;
    private static readonly List<Button> RowButtons = new();
    private static bool _open, _typing, _buttonFailed;
    private static int _row, _openedFrame, _page;
    private static double _nextLook, _nextDraw;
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
        var keyboard = Keyboard.current;
        if (!_open)
        {
            if (keyboard != null && Keys.PressedRaw(keyboard[Key.L])) Open();
            return;
        }
        if (keyboard == null) return;
        if (Keys.PressedRaw(keyboard[Key.Escape])) { Close(); return; }
        if (_typing) TypeCode(keyboard);
        else Navigate(keyboard);
        if (Peer.Now >= _nextDraw) { _nextDraw = Peer.Now + 0.25; Draw(); }
    }

    private static void CreateButton()
    {
        if (_buttonFailed) return;
        try
        {
            var template = _menu._continue;
            _template = template;
            _button = Object.Instantiate(template, template.transform.parent);
            _button.name = "CarrotCoop Lobby Button";
            _button.onClick.RemoveAllListeners();
            var label = _button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null) label.text = "CO-OP";
            OriginalButtonStates.Clear();
            foreach (var button in _menu.GetComponentsInChildren<Button>(true))
                OriginalButtonStates[button] = button.gameObject.activeSelf;
            Plugin.Logger.LogInfo("CO-OP button created in the main menu.");
        }
        catch (Exception e)
        {
            _buttonFailed = true;
            Plugin.Logger.LogError($"Couldn't create the CO-OP menu button: {e}");
        }
    }

    internal static void Open()
    {
        _open = true;
        _row = 0;
        _page = 0;
        _openedFrame = Time.frameCount;
        _nextDraw = 0;
        Hud.SetPrompt(null);
        BuildLobbyScreen();
        Plugin.Logger.LogInfo("CO-OP lobby opened.");
    }

    private static void Close()
    {
        _open = false;
        StopTyping();
        if (_lobbyRoot != null) _lobbyRoot.SetActive(false);
        RestoreMainMenu();
    }

    private static void BuildLobbyScreen()
    {
        if (_menu == null) return;
        if (_lobbyRoot == null)
        {
            _lobbyRoot = Object.Instantiate(_menu.gameObject, _menu.transform.parent);
            _lobbyRoot.name = "CarrotCoop Lobby Screen";
            var screen = _lobbyRoot.GetComponent<MenuScreen>();
            if (screen != null) screen.enabled = false;
            foreach (var button in _lobbyRoot.GetComponentsInChildren<Button>(true)) button.gameObject.SetActive(false);
        }
        foreach (var (button, active) in OriginalButtonStates)
            if (button != null) button.gameObject.SetActive(false);
        _lobbyRoot.SetActive(true);
    }

    private static Transform FindChild(Transform root, string name)
    {
        for (int i = 0; i < root.childCount; i++)
        {
            var child = root.GetChild(i);
            if (child.name == name) return child;
            var found = FindChild(child, name);
            if (found != null) return found;
        }
        return null;
    }

    private static void RestoreMainMenu()
    {
        if (_menu == null) return;
        _menu.enabled = true;
        _menu.gameObject.SetActive(true);
        foreach (var (button, active) in OriginalButtonStates)
            if (button != null) button.gameObject.SetActive(active);
    }

    private static bool HasSavedWorld => SaveSlots.Enabled
        ? SaveSlots.HasActiveWorld
        : File.Exists(Path.Combine(Application.persistentDataPath, "Game", "World.bin"));

    private static List<(string Text, Action Do)> Rows()
    {
        var rows = new List<(string, Action)>();
        bool canContinue = HasSavedWorld;
        rows.Add((Plugin.Net.Mode == NetMode.Join ? "Join host world" : canContinue ? "Continue world" : "Create world", StartGame));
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
        bool canContinue = HasSavedWorld;
        Close();
        if (canContinue) _menu.OnContinueButton();
        else _menu.OnNewGameButton();
    }

    private static void Draw()
    {
        if (_lobbyRoot == null) return;
        var rows = Rows();
        int pages = Math.Max(1, (rows.Count + 4) / 5);
        _page = Math.Clamp(_page, 0, pages - 1);
        int start = _page * 5;
        for (int i = 0; i < 5; i++)
        {
            int index = start + i;
            string text = null;
            Action action = null;
            if (index < rows.Count) { text = rows[index].Text; action = rows[index].Do; }
            else if (pages > 1 && i == 4) { text = "Next page"; action = () => { _page = (_page + 1) % pages; _nextDraw = 0; }; }
            SetRowButton(i, index, text, action);
        }
    }

    private static void SetRowButton(int slot, int index, string text, Action action)
    {
        while (RowButtons.Count <= slot)
        {
            var template = _template;
            var parent = FindChild(_lobbyRoot.transform, template.transform.parent.name) ?? _lobbyRoot.transform;
            var button = Object.Instantiate(template, parent);
            button.onClick.RemoveAllListeners();
            RowButtons.Add(button);
        }
        var current = RowButtons[slot];
        if (text == null) { current.gameObject.SetActive(false); return; }
        current.gameObject.SetActive(true);
        current.name = $"CarrotCoop Lobby Row {index}";
        current.interactable = action != null;
        var label = current.GetComponentInChildren<TextMeshProUGUI>();
        if (label != null) { label.text = text; label.color = index == _row ? new Color(1f, 0.85f, 0.35f) : Color.white; }
    }

    internal static void ActivateRow(int index)
    {
        var rows = Rows();
        if (index >= 0 && index < rows.Count) rows[index].Do?.Invoke();
    }
}

[HarmonyPatch]
internal static class LobbyButtonPatch
{
    [HarmonyPrefix, HarmonyPatch(typeof(Button), nameof(Button.OnPointerClick))]
    private static void BeforeClick(Button __instance)
    {
        if (__instance.name == "CarrotCoop Lobby Button") LobbyMenu.Open();
        else if (__instance.name.StartsWith("CarrotCoop Lobby Row ") && int.TryParse(__instance.name.Substring(21), out int index)) LobbyMenu.ActivateRow(index);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Button), nameof(Button.OnSubmit))]
    private static void BeforeSubmit(Button __instance)
    {
        if (__instance.name == "CarrotCoop Lobby Button") LobbyMenu.Open();
        else if (__instance.name.StartsWith("CarrotCoop Lobby Row ") && int.TryParse(__instance.name.Substring(21), out int index)) LobbyMenu.ActivateRow(index);
    }
}
