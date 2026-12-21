using Rig.Core.Storage;
using Rig.Core.Workspace;

namespace Rig.Core.Tests.Storage;

/// <summary><see cref="ToolAlignment"/> names install drift, catalog drift, and a factory machine that has not reported.</summary>
public sealed class ToolAlignmentTests
{
    private static readonly ToolObservation[] Mine = [new("git", true), new("rg", true)];

    [Fact]
    public void A_factory_machine_alone_has_only_itself()
    {
        var lines = ToolAlignment.FleetLines(factory: true, "local", Mine, [], []);

        Assert.Equal([new FleetLine("fleet only-this", false)], lines);
    }

    [Fact]
    public void A_machine_outside_the_fleet_with_nobody_else_is_fleet_none()
    {
        var lines = ToolAlignment.FleetLines(factory: false, "local", Mine, [], []);

        Assert.Equal([new FleetLine("fleet none", false)], lines);
    }

    [Fact]
    public void An_empty_peer_is_unreported_and_a_matching_peer_is_named()
    {
        var members = new MachineMember[]
        {
            new("local", MachineRole.Factory, true),
            new("peer", MachineRole.Factory, false),
            new("person", MachineRole.Personal, false),
            new("quiet", MachineRole.Factory, false),
        };
        var stored = new MachineTool[]
        {
            new("local", "git", false, true),
            new("peer", "git", true, false),
            new("peer", "rg", true, false),
            new("person", "git", false, false),
        };

        var lines = ToolAlignment.FleetLines(factory: true, "local", Mine, members, stored);

        Assert.Equal([new FleetLine("fleet peer match", false), new FleetLine("fleet quiet unreported", false)], lines);
    }

    [Fact]
    public void Install_and_catalog_differences_are_named()
    {
        var members = new MachineMember[] { new("peer", MachineRole.Factory, false) };
        var stored = new MachineTool[]
        {
            new("peer", "extra", true, false),
            new("peer", "git", false, false),
        };

        var lines = ToolAlignment.FleetLines(factory: false, "local", Mine, members, stored);

        Assert.Equal(
            [
                new FleetLine("fleet peer install git here=1 there=0", true),
                new FleetLine("fleet peer catalog rg", true),
                new FleetLine("fleet peer catalog extra", true),
            ],
            lines);
    }
}
