using System.Text.Json;
using ClassicUO.Game;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public class OrganizerListTests
{
    [Fact]
    public void OrganizerKeepsLegacyFirstListAndPersistsAdditionalListsInOrder()
    {
        const string json = """
            {"Name":"Restock","SourceContSerial":1073741825,"DestContSerial":1073741826,
             "SharedItemListId":"00000000-0000-0000-0000-000000000001",
             "AdditionalRoutes":[
                {"SourceContSerial":1073741826,"DestContSerial":1073741827,
                 "SharedItemListId":"00000000-0000-0000-0000-000000000002",
                 "IgnoreItemListId":"00000000-0000-0000-0000-000000000003"},
                {"DestContSerial":1073741828}
             ]}
            """;
        var config = JsonSerializer.Deserialize(json, OrganizerAgentContext.Default.OrganizerConfig);
        var exported = JsonSerializer.Serialize(config, OrganizerAgentContext.Default.OrganizerConfig);
        var reloaded = JsonSerializer.Deserialize(exported, OrganizerAgentContext.Default.OrganizerConfig);

        Assert.Collection(reloaded.Routes,
            first => Assert.Equal(1073741825u, first.SourceContSerial),
            second =>
            {
                Assert.Equal(1073741826u, second.SourceContSerial);
                Assert.Equal(1073741827u, second.DestContSerial);
                Assert.Equal(System.Guid.Parse("00000000-0000-0000-0000-000000000002"), second.SharedItemListId);
                Assert.Equal(System.Guid.Parse("00000000-0000-0000-0000-000000000003"), second.IgnoreItemListId);
            },
            third =>
            {
                Assert.Equal(0u, third.SourceContSerial);
                Assert.Equal(1073741828u, third.DestContSerial);
            });

        var copy = reloaded.AdditionalRoutes[0].Copy();
        copy.DestContSerial = 42;
        Assert.Equal(1073741827u, reloaded.AdditionalRoutes[0].DestContSerial);
    }

    [Fact]
    public void LegacyOrganizerExportCarriesAmountsAndDestinationsIntoSharedItems()
    {
        const string json = """
            {"Name":"Restock","ItemConfigs":[
                {"Graphic":3821,"Amount":50,"DestContSerial":1073741840},
                {"Graphic":3903,"Enabled":false}
            ]}
            """;
        var config = JsonSerializer.Deserialize(json, OrganizerAgentContext.Default.OrganizerConfig);

        var item = Assert.Single(config.BuildMigratedItems(null));

        Assert.Equal(0x0EED, item.Graphic);
        Assert.Equal(ushort.MaxValue, item.Hue);
        Assert.Equal(50, item.MaxAmount);
        Assert.Equal(0x40000010u, item.DestinationContainer);
    }

    [Fact]
    public void LinkedOrganizerMigrationKeepsSharedMembershipAndIsolatesOverrides()
    {
        var gold = new SharedItem(0x0EED, 0, "Gold") { RegexSearch = "reward", MaxAmount = 5 };
        var arrows = new SharedItem(0x0F3F, 0, "Arrows");
        var bandages = new SharedItem(0x0E21, 0, "Bandages");
        var main = new SharedItemList { Items = [gold, arrows, bandages] };
        var config = new OrganizerConfig
        {
            SharedItemListId = main.Id,
            LegacyItemConfigs =
            [
                new() { Graphic = gold.Graphic, Hue = gold.Hue, Amount = 25, DestContSerial = 0x40000010 },
                new() { Graphic = arrows.Graphic, Hue = arrows.Hue, Enabled = false },
                new() { Graphic = 0x0F7A }
            ]
        };

        Assert.Equal(
            new[] { gold with { MaxAmount = 25, DestinationContainer = 0x40000010 }, bandages },
            config.BuildMigratedItems(main));
        Assert.Equal(new[] { gold, arrows, bandages }, main.Items);
    }

    [Fact]
    public void OrganizerSelectsTheFirstMatchingSharedRuleByGraphicHueAndProperties()
    {
        Client.UnitTestingActive = true;
        var world = new World();
        var item = new Item(world) { Graphic = 0x0EED, Hue = 3, OPLName = "Gold", OPLData = "\nQuest reward" };
        var exact = new SharedItem(item.Graphic, item.Hue, "Quest gold") { RegexSearch = "^Quest reward$" };
        var fallback = new SharedItem(item.Graphic, ushort.MaxValue, "All gold");
        var list = new SharedItemList { Items = [exact, fallback] };

        Assert.Same(exact, list.Find(item));
        item.OPLData = "\nTreasure";
        Assert.Same(fallback, list.Find(item));
        item.Graphic = 0x0F3F;
        Assert.Null(list.Find(item));
        world.Clear();
    }

    [Fact]
    public void OrganizerMaximumCountsAllDestinationHuesThatMatchTheSelectedRule()
    {
        Client.UnitTestingActive = true;
        var world = new World();
        var destination = new Item(world);
        var firstStack = new Item(world) { Graphic = 0x0EED, Hue = 1, Amount = 3, OPLName = "Reward gold" };
        var secondStack = new Item(world) { Graphic = 0x0EED, Hue = 2, Amount = 4, OPLName = "Reward gold" };
        var unmatchedStack = new Item(world) { Graphic = 0x0EED, Hue = 2, Amount = 20, OPLName = "Ordinary gold" };
        destination.PushToBack(firstStack);
        destination.PushToBack(secondStack);
        destination.PushToBack(unmatchedStack);
        var sourceItem = new Item(world) { Graphic = 0x0EED, Hue = 3, Amount = 30, OPLName = "Reward gold" };
        var limit = new SharedItem(0x0EED, ushort.MaxValue, "Reward gold") { RegexSearch = "^Reward gold$", MaxAmount = 10 };

        Assert.Equal((ushort)3, OrganizerAgent.GetAmountToMove(sourceItem, destination, limit, sameContainer: false));

        secondStack.Amount = 7;
        Assert.Equal((ushort)0, OrganizerAgent.GetAmountToMove(sourceItem, destination, limit, sameContainer: false));
        world.Clear();
    }
}
