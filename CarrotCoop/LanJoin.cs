using QuadrillionCarrots.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace CarrotCoop;

/// <summary>Discoverable LAN/Radmin games in the main menu. Auto UDP hosts locally until F7 joins a discovered peer.</summary>
internal static class LanJoin
{
    private static MenuScreen _menu;
    private static bool _starting;
    private static double _startedAt, _nextLook;

    private static bool InWorld => Time.frameCount - PlayerUpdatePatch.LastFrame <= 2;

    internal static void Tick()
    {
        if (Plugin.Net is not UdpPeer udp || !udp.Auto || InWorld) return;
        udp.MenuTick();
        double now = Peer.Now;
        if (now >= _nextLook)
        {
            _nextLook = now + 0.5;
            _menu = Object.FindObjectOfType<MenuScreen>();
            if (_menu != null && !_menu.isActiveAndEnabled) _menu = null;
        }
        if (_starting && now - _startedAt > 30) _starting = false;
        if (_menu == null || _starting) { Hud.SetPrompt(null); Hud.Tick(); return; }

        if (udp.Busy || udp.HostingFriends.Count == 0)
        {
            Hud.SetPrompt(null);
            Hud.Tick();
            return;
        }

        var game = udp.DiscoveredHosts[0];
        var endpoint = game.EndPoint;
        var name = game.Name;
        Hud.SetPrompt($"{name} ({endpoint.Address}), {game.Players}/{game.MaxPlayers} players, v{game.Version}, {game.PingMs} ms. Press {Invites.JoinKey} to join over Radmin/UDP.");
        var keyboard = Keyboard.current;
        if (keyboard != null && Keys.Pressed(keyboard[Invites.JoinKey]) && udp.JoinFriend(endpoint))
            Start($"Joining {name} over Radmin/UDP: loading your save first...");
        Hud.Tick();
    }

    private static void Start(string message)
    {
        _starting = true;
        _startedAt = Peer.Now;
        Hud.SetPrompt(null);
        Hud.Show(message, seconds: 10);
        var cont = _menu._continue;
        bool canContinue = cont != null && cont.gameObject.activeInHierarchy && cont.interactable;
        Plugin.Logger.LogInfo($"LAN join: starting the game ({(canContinue ? "Continue" : "New Game")}).");
        if (canContinue) _menu.OnContinueButton();
        else _menu.OnNewGameButton();
    }
}
