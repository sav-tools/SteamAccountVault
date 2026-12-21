using SAV.Core;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The batch group rename. Every test here is a scenario an independent
/// review reproduced against the shipped dialog, where renames were applied
/// one at a time against live data.
/// </summary>
public class GroupRenamePlanTests
{
    private static GroupRenamePlan.Rename R(string from, string? to) => new(from, to);

    [Fact]
    public void A_chain_does_not_carry_accounts_along_it()
    {
        // A -> B and B -> C in one dialog session. Applied in order against
        // live data, the first rename moved A's account into B and the second
        // then found it there and moved it on to C, so both accounts ended up
        // in C and which one had been where was gone.
        var plan = GroupRenamePlan.Build(["A", "B"], [R("A", "B"), R("B", "C")]);

        Assert.Equal(2, plan.Count);
        Assert.Equal("B", plan.Single(a => a.Index == 0).Group);
        Assert.Equal("C", plan.Single(a => a.Index == 1).Group);
    }

    [Fact]
    public void A_swap_does_not_collapse_the_two_groups()
    {
        var plan = GroupRenamePlan.Build(["A", "B"], [R("A", "B"), R("B", "A")]);

        Assert.Equal("B", plan.Single(a => a.Index == 0).Group);
        Assert.Equal("A", plan.Single(a => a.Index == 1).Group);
    }

    [Fact]
    public void The_order_the_renames_arrive_in_makes_no_difference()
    {
        var forwards = GroupRenamePlan.Build(["A", "B"], [R("A", "B"), R("B", "C")]);
        var backwards = GroupRenamePlan.Build(["A", "B"], [R("B", "C"), R("A", "B")]);

        Assert.Equal(forwards.OrderBy(a => a.Index), backwards.OrderBy(a => a.Index));
    }

    [Fact]
    public void A_removal_clears_the_group_and_keeps_the_account()
    {
        // The account is still in the plan -- it is being saved with no group,
        // not deleted. Deleting a label must never delete what it labelled.
        var plan = GroupRenamePlan.Build(["A", "A", "B"], [R("A", null)]);

        Assert.Equal(2, plan.Count);
        Assert.All(plan, a => Assert.Null(a.Group));
        Assert.DoesNotContain(plan, a => a.Index == 2);
    }

    [Fact]
    public void A_blank_target_is_a_removal()
    {
        var plan = GroupRenamePlan.Build(["A"], [R("A", "   ")]);
        Assert.Null(plan.Single().Group);
    }

    [Fact]
    public void Renaming_a_group_that_matches_nothing_is_an_empty_plan()
    {
        // Not success. The old code returned true for this, because it folded
        // an empty list with a seed of true, so the dialog reported a rename
        // that had not happened to anything.
        Assert.Empty(GroupRenamePlan.Build(["A"], [R("Nowhere", "Somewhere")]));
    }

    [Fact]
    public void Accounts_with_no_group_are_never_touched()
    {
        Assert.Empty(GroupRenamePlan.Build([null, "", "   "], [R("A", "B")]));
    }

    [Fact]
    public void A_rename_to_the_same_name_is_not_work()
    {
        Assert.Empty(GroupRenamePlan.Build(["A"], [R("A", "A")]));
        Assert.Empty(GroupRenamePlan.Build(["A"], [R("A", "  A  ")]));
    }

    [Fact]
    public void Matching_a_group_ignores_case_and_surrounding_space()
    {
        var plan = GroupRenamePlan.Build(["  main  "], [R("MAIN", "Primary")]);
        Assert.Equal("Primary", plan.Single().Group);
    }

    [Fact]
    public void Merging_one_group_into_another_that_exists_is_allowed()
    {
        // Asked for explicitly: rename A to B while B already has accounts.
        // Only A's accounts are saved; B's are already where they belong.
        var plan = GroupRenamePlan.Build(["A", "B"], [R("A", "B")]);
        Assert.Equal(0, plan.Single().Index);
    }

    [Fact]
    public void The_first_rename_for_a_source_wins()
    {
        var plan = GroupRenamePlan.Build(["A"], [R("A", "First"), R("A", "Second")]);
        Assert.Equal("First", plan.Single().Group);
    }
}
