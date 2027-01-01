using System;
using System.Collections.Generic;
using System.Linq;

namespace LastShift;

/// <summary>What the host knows about the others. Knows nothing about the game, so that it can be tested without it.</summary>
public sealed class TeamRules
{
    // Everyone reports once a second. Whoever does not, has no mod or a bad connection, and nobody waits for them.
    public const float SecondsUntilSilent = 6;

    private readonly Dictionary<string, (MemberStatus Status, float Time)> _members = new();

    public void Clear()
    {
        _members.Clear();
    }

    public void Heard(string id, MemberStatus status, float now)
    {
        _members[id] = (status, now);
    }

    public bool IsSpeaking(string id, float now)
    {
        return _members.TryGetValue(id, out var member) && now - member.Time < SecondsUntilSilent;
    }

    /// <summary>Was there once. Not the same as somebody who did not say anything yet.</summary>
    public bool IsGone(string id, float now)
    {
        return _members.ContainsKey(id) && !IsSpeaking(id, now);
    }

    public bool IsDown(string id)
    {
        return _members.TryGetValue(id, out var member) && member.Status.Down;
    }

    /// <param name="present">Everyone else who is in the raid.</param>
    public int Ready(IEnumerable<string> present, int run, int wave, float now)
    {
        return Speaking(present, now).Count(status => status.Run == run && status.Ready >= wave);
    }

    public int Speakers(IEnumerable<string> present, float now)
    {
        return Speaking(present, now).Count();
    }

    public bool AllReady(IEnumerable<string> present, int run, int wave, float now)
    {
        return Speaking(present, now).All(status => status.Run == run && status.Ready >= wave);
    }

    /// <summary>Whether none of them is still up.</summary>
    public bool AllDown(IEnumerable<string> present, int run, float now)
    {
        return Speaking(present, now).All(status => status.Run == run && status.Down);
    }

    public bool Any(IEnumerable<string> present, int run, float now, Func<MemberStatus, bool> what)
    {
        return Speaking(present, now).Any(status => status.Run == run && what(status));
    }

    private IEnumerable<MemberStatus> Speaking(IEnumerable<string> present, float now)
    {
        foreach (var id in present)
        {
            if (_members.TryGetValue(id, out var member) && now - member.Time < SecondsUntilSilent)
            {
                yield return member.Status;
            }
        }
    }
}
