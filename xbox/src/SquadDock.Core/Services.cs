// UI-facing service abstractions. The UI (MainPage) depends only on these interfaces.
// The ONLY implementations in this prototype are offline: local sample fixtures and an
// always-unavailable voice session. There is deliberately no implementation that talks
// to any network, account, platform social service or audio device.

using System.Collections.Generic;

namespace SquadDock.Core
{
    public sealed class PartyMember
    {
        public string Name { get; private set; }
        public string Role { get; private set; }
        public string VoiceState { get; private set; }

        public PartyMember(string name, string role, string voiceState)
        {
            Name = name;
            Role = role;
            VoiceState = voiceState;
        }
    }

    public sealed class Friend
    {
        public string Name { get; private set; }
        public string Presence { get; private set; }

        public Friend(string name, string presence)
        {
            Name = name;
            Presence = presence;
        }
    }

    public sealed class FixtureData
    {
        public IReadOnlyList<PartyMember> Party { get; private set; }
        public IReadOnlyList<Friend> Friends { get; private set; }

        public FixtureData(IReadOnlyList<PartyMember> party, IReadOnlyList<Friend> friends)
        {
            Party = party;
            Friends = friends;
        }
    }

    public interface IPartyService
    {
        // True only for data that comes from local fictional fixtures.
        bool IsSampleData { get; }
        IReadOnlyList<PartyMember> GetMembers();
    }

    public interface IFriendsService
    {
        bool IsSampleData { get; }
        IReadOnlyList<Friend> GetFriends();
    }

    // Audio/voice abstraction kept separate from the UI so a future, separately reviewed
    // implementation could be swapped in. The prototype has no such implementation.
    public interface IAudioService
    {
        bool IsAvailable { get; }
        // Human-readable, always shown to the user on the Voice screen.
        string StatusText { get; }
    }

    public sealed class OfflineFixtureService : IPartyService, IFriendsService
    {
        private readonly FixtureData _data;

        public OfflineFixtureService(FixtureData data)
        {
            _data = data;
        }

        public bool IsSampleData
        {
            get { return true; }
        }

        public IReadOnlyList<PartyMember> GetMembers()
        {
            return _data.Party;
        }

        public IReadOnlyList<Friend> GetFriends()
        {
            return _data.Friends;
        }
    }

    public sealed class UnavailableAudioService : IAudioService
    {
        public bool IsAvailable
        {
            get { return false; }
        }

        public string StatusText
        {
            get
            {
                return "Voice is not available in this prototype. "
                    + "The app does not request the microphone, and no audio is captured, recorded or stored.";
            }
        }
    }
}
