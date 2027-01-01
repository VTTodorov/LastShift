using System;
using Comfort.Common;
using EFT;
using JsonType;
using SPTushonka.Common.Http;
using UnityEngine;

namespace LastShift;

/// <summary>What Last Shift does outside a raid: the last score, and making a raid a run.</summary>
internal static class Menu
{
    private const KeyCode Key = KeyCode.F7;
    private const float NoticeSeconds = 6;
    private const float ScoreSeconds = 25;

    private static bool _wanted;
    private static string _notice = "";
    private static float _noticeUntil;
    private static (string Title, string Text)? _score;
    private static float _scoreUntil;
    private static string _best = "";

    public static void Tick()
    {
        var world = Singleton<GameWorld>.Instance;

        // The world alone says nothing: the game can keep an empty one after a raid or the hideout.
        if (world?.MainPlayer != null && world.LocationId != LocationSettings.Location.HIDEOUT_ID)
        {
            return;
        }

        MapEntry.Tick();
        if (MapEntry.Failed && Input.GetKeyDown(Key))
        {
            LastShiftPlugin.Detail($"{Key} pressed. World: {(world == null ? "none" : $"'{world.LocationId}', player {world.MainPlayer != null}")}.");
            Switch();
        }

        if (Time.unscaledTime < _noticeUntil)
        {
            Hud.ShowTitle(_notice, "");
        }
        else if (_wanted)
        {
            Hud.ShowTitle("LAST SHIFT IS ON", $"Start a Factory raid as your PMC.  F7: turn off{_best}");
        }
        else if (_score != null)
        {
            // Counts from the first moment it can be seen.
            _scoreUntil = _scoreUntil == 0 ? Time.unscaledTime + ScoreSeconds : _scoreUntil;
            Hud.ShowTitle(_score.Value.Title, _score.Value.Text);
            if (Time.unscaledTime >= _scoreUntil)
            {
                _score = null;
            }
        }
        else
        {
            Hud.HideAll();
        }
    }

    public static void ShowScore(string title, string text)
    {
        _score = (title, text);
        _scoreUntil = 0;
    }

    /// <summary>Tells the server what kind of raid is about to start, before it hears of the raid itself.</summary>
    public static void RaidStarts()
    {
        var run = MapEntry.TakeChoice() || _wanted;
        if (Team.IsGuest)
        {
            // Whoever joins a run is in it, wherever they clicked. And whoever chose one is always protected, whatever the host plays.
            run = Team.JoinsRun(run);
            LastShiftPlugin.Detail(run ? "Joining as a guest of a run, or protected anyway." : "The host's raid is not a run.");
            return;
        }

        if (run && Team.IsBroken)
        {
            // Without the link nobody would take the player's own gear off.
            LastShiftPlugin.LogSource.LogError("This is a normal raid, because Last Shift could not connect to Fika.");
            run = false;
        }

        RequestHandler.GetJson(run ? "/lastshift/on" : "/lastshift/off");
        LastShiftPlugin.Detail(run ? "Asked the server for a run." : "This raid is not a run.");
    }

    /// <summary>One press is good for one raid.</summary>
    public static void Used()
    {
        _wanted = false;
        _noticeUntil = 0;
    }

    private static void Switch()
    {
        try
        {
            var next = !_wanted;
            if (!RequestHandler.GetJson(next ? "/lastshift/on" : "/lastshift/off").Contains("yes"))
            {
                throw new InvalidOperationException("The server does not know this mod.");
            }

            _wanted = next;
            _score = null;
            var best = next ? Scoring.Best() : null;
            _best = best == null ? "" : $"\nBest score: {best.Points:N0} in {best.Waves} waves";
            _notice = "Last Shift is off";
            _noticeUntil = next ? 0 : Time.unscaledTime + 2;
        }
        catch (Exception exception)
        {
            _notice = "Last Shift's server part is not running";
            _noticeUntil = Time.unscaledTime + NoticeSeconds;
            LastShiftPlugin.LogSource.LogError($"Could not switch the run on or off. {exception.Message}");
        }
    }
}
