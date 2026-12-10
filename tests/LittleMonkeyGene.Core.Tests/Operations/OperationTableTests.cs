using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests.Operations;

public sealed class OperationTableTests
{
    [Fact]
    public void Entries_are_built_once()
    {
        var calls = 0;
        var table = new OperationTable<DbContext>(() =>
        {
            calls++;
            return [Cancel()];
        });

        _ = table.Entries;
        table.Entries.Should().ContainSingle().Which.Name.Should().Be("Cancel");
        table.Entries[0].ResultIsNullable.Should().BeTrue();

        calls.Should().Be(1);
    }

    [Fact]
    public void CreateArgs_builds_the_record()
    {
        var args = Cancel().CreateArgs(new Dictionary<string, object?> { ["Reason"] = "late" });

        args.Should().Be(new CancelArgs("late"));
    }

    [Fact]
    public void A_missing_required_parameter_throws()
    {
        var act = () => Cancel().CreateArgs(new Dictionary<string, object?>());

        act.Should().Throw<ArgumentException>().WithMessage("The parameter Reason of Cancel is required.");
    }

    [Fact]
    public void A_missing_nullable_parameter_is_passed_on()
    {
        var entry = new OperationEntry<CancelArgs>(
            "Cancel",
            typeof(OperationTableTests),
            null,
            [new ParameterEntry("Reason", typeof(string), true, false, null)],
            [],
            false,
            values => new CancelArgs((string?)values.GetValueOrDefault("Reason")));

        entry.CreateArgs(new Dictionary<string, object?>()).Should().Be(new CancelArgs(null));
    }

    [Fact]
    public void A_record_member_reads_the_value()
    {
        var record = new RecordEntry<Revenue>(
            [
                new RecordMember<Revenue>("Total", typeof(decimal), false, false, null, r => r.Total),
                new RecordMember<Revenue>("Count", typeof(int), false, false, null, r => r.Count),
            ],
            null);

        record.ClrType.Should().Be<Revenue>();
        record.Create.Should().BeNull();
        record.Members.Select(m => m.Name).Should().Equal("Total", "Count");
        record.TypedMembers[0].Get(new Revenue(12.5m, 3)).Should().Be(12.5m);
    }

    [Fact]
    public void A_nested_record_is_described_through_its_record_type()
    {
        var range = new RecordEntry<Range>(
            [
                new RecordMember<Range>("From", typeof(decimal), false, false, null, r => r.From),
                new RecordMember<Range>("To", typeof(decimal), false, false, null, r => r.To),
            ],
            values => new Range((decimal)values["From"]!, (decimal)values["To"]!));
        var entry = new OperationEntry<Filter>(
            "Find",
            typeof(OperationTableTests),
            null,
            [new ParameterEntry("Price", typeof(Range), false, false, typeof(Range))],
            [range],
            false,
            values => new Filter((Range)values["Price"]!));

        entry.Parameters[0].RecordType.Should().Be<Range>();
        entry.Records.Should().ContainSingle().Which.Should().BeSameAs(range);
        range.Create!(new Dictionary<string, object?> { ["From"] = 1m, ["To"] = 2m }).Should().Be(new Range(1m, 2m));
        entry.CreateArgs(new Dictionary<string, object?> { ["Price"] = new Range(1m, 2m) })
            .Should().Be(new Filter(new Range(1m, 2m)));
    }

    [Fact]
    public void CreateRecord_checks_the_required_members()
    {
        var range = RangeEntry();

        range.CreateRecord(new Dictionary<string, object?> { ["From"] = 1m, ["To"] = 2m }, "Find").Should().Be(new Range(1m, 2m));
        var act = () => range.CreateRecord(new Dictionary<string, object?> { ["From"] = 1m, ["To"] = null }, "Find");

        act.Should().Throw<ArgumentException>().WithMessage("The parameter To of Find is required.");
    }

    [Fact]
    public void CreateRecord_passes_a_missing_nullable_member_on()
    {
        var entry = new RecordEntry<CancelArgs>(
            [new RecordMember<CancelArgs>("Reason", typeof(string), true, false, null, r => r.Reason)],
            values => new CancelArgs((string?)values.GetValueOrDefault("Reason")));

        entry.CreateRecord(new Dictionary<string, object?>(), "Cancel").Should().Be(new CancelArgs(null));
    }

    [Fact]
    public void CreateRecord_refuses_a_result_only_record()
    {
        var revenue = new RecordEntry<Revenue>([], null);

        var act = () => revenue.CreateRecord(new Dictionary<string, object?>(), "Report");

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Guard_turns_the_records_argument_exception_into_a_bad_argument_with_its_message()
    {
        var thrown = new ArgumentOutOfRangeException("quantity", "Quantity must be positive.");
        var create = OperationArgumentException.Guard<CancelArgs>(_ => throw thrown);

        var act = () => create(new Dictionary<string, object?>());

        act.Should().Throw<OperationArgumentException>()
            .WithMessage(thrown.Message)
            .WithInnerException<ArgumentOutOfRangeException>().Which.Should().BeSameAs(thrown);
    }

    [Fact]
    public void Guard_passes_a_bad_argument_and_any_other_exception_as_they_are()
    {
        var refused = new OperationArgumentException("The parameter Reason of Cancel is required.");
        var bug = new InvalidOperationException("A bug in the table.");

        var refusedAct = () => OperationArgumentException.Guard<CancelArgs>(_ => throw refused)(new Dictionary<string, object?>());
        var bugAct = () => OperationArgumentException.Guard<CancelArgs>(_ => throw bug)(new Dictionary<string, object?>());

        refusedAct.Should().Throw<OperationArgumentException>().Which.Should().BeSameAs(refused);
        bugAct.Should().Throw<InvalidOperationException>().Which.Should().BeSameAs(bug);
        OperationArgumentException.Guard(static v => new CancelArgs((string?)v["Reason"]))(new Dictionary<string, object?> { ["Reason"] = "late" })
            .Should().Be(new CancelArgs("late"));
    }

    private static RecordEntry<Range> RangeEntry() => new(
        [
            new RecordMember<Range>("From", typeof(decimal), false, false, null, r => r.From),
            new RecordMember<Range>("To", typeof(decimal), false, false, null, r => r.To),
        ],
        values => new Range((decimal)values["From"]!, (decimal)values["To"]!));

    private static OperationEntry<CancelArgs> Cancel() => new(
        "Cancel",
        typeof(OperationTableTests),
        null,
        [new ParameterEntry("Reason", typeof(string), false, false, null)],
        [],
        true,
        values => new CancelArgs((string)values["Reason"]!));

    private sealed record CancelArgs(string? Reason);

    private sealed record Revenue(decimal Total, int Count);

    private sealed record Range(decimal From, decimal To);

    private sealed record Filter(Range Price);
}
