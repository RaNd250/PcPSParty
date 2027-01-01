using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SquadDock.Core;
using Windows.Data.Json;
using Windows.Storage;

namespace SquadDock.Xbox
{
    // Reads the fictional sample data packaged with the app (ms-appx, local package only).
    // Same file the Python tests validate: xbox/fixtures/fixtures.json.
    internal static class FixtureLoader
    {
        public static async Task<FixtureData> LoadAsync()
        {
            StorageFile file = await StorageFile.GetFileFromApplicationUriAsync(
                new Uri("ms-appx:///Fixtures/fixtures.json"));
            string text = await FileIO.ReadTextAsync(file);
            JsonObject root = JsonObject.Parse(text);

            List<PartyMember> party = new List<PartyMember>();
            foreach (IJsonValue item in root.GetNamedArray("party"))
            {
                JsonObject o = item.GetObject();
                party.Add(new PartyMember(
                    o.GetNamedString("name"), o.GetNamedString("role"), o.GetNamedString("voice")));
            }

            List<Friend> friends = new List<Friend>();
            foreach (IJsonValue item in root.GetNamedArray("friends"))
            {
                JsonObject o = item.GetObject();
                friends.Add(new Friend(o.GetNamedString("name"), o.GetNamedString("presence")));
            }

            return new FixtureData(party, friends);
        }
    }
}
