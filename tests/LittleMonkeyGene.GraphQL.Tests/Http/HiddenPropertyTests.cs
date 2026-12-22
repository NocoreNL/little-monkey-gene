using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LittleMonkeyGene.GraphQL.Tests.Models;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// A hidden scalar property over GraphQL: an account's <see cref="Account.InternalNote"/>, seeded with values that start
/// with <see cref="Value"/>, is hidden by the API configuration. It is absent from the schema, refused as an unknown
/// field in selections, <c>where</c>, <c>order</c> and mutation inputs, never in a response, and never selected for a
/// client.
/// </summary>
public sealed class HiddenPropertyTests
{
    /// <summary>
    /// The hidden property's GraphQL field name.
    /// </summary>
    private const string Hidden = "internalNote";

    /// <summary>
    /// An unknown field name of the same length as <see cref="Hidden"/>, so that the errors' locations match.
    /// </summary>
    private const string Unknown = "externalNote";

    /// <summary>
    /// An exposed field of the same type, which the positive controls use instead.
    /// </summary>
    private const string Exposed = "note";

    /// <summary>
    /// The start of every value of the hidden property, the seeded ones and the one <see cref="NoteOnInsert"/> sets.
    /// </summary>
    private const string Value = "Q7X9";

    /// <summary>
    /// The extension by which Hot Chocolate identifies a validation error: the section of the GraphQL specification the
    /// document breaks. Hot Chocolate 16 gives these errors no <c>code</c>.
    /// </summary>
    private const string SpecifiedBy = "specifiedBy";

    /// <summary>
    /// The section of the specification an unknown field in a selection breaks.
    /// </summary>
    private const string FieldSelections = "https://spec.graphql.org/September2025/#sec-Field-Selections";

    /// <summary>
    /// The section of the specification an unknown field of an input object literal breaks.
    /// </summary>
    private const string InputObjectFieldNames = "https://spec.graphql.org/September2025/#sec-Input-Object-Field-Names";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sdl_has_no_field_or_input_for_it()
    {
        await using var plain = await LedgerHost.StartAsync();
        await using var host = await StartAsync();

        var control = await plain.Client.GetStringAsync("/graphql?sdl", Ct);
        var sdl = await host.Client.GetStringAsync("/graphql?sdl", Ct);

        // The control: without the configuration the object, filter, sort and input types of accounts, and of the
        // derived savings accounts, have the field.
        string[] types =
        [
            "type Account ",
            "type SavingsAccount ",
            "input AccountFilterInput ",
            "input AccountReferenceFilterInput ",
            "input AccountSortInput ",
            "input SavingsAccountFilterInput ",
            "input CreateAccountInput ",
            "input UpdateAccountInput ",
        ];
        foreach (var type in types)
        {
            TypeOf(control, type).Should().Contain($"{Hidden}:", type);
            TypeOf(sdl, type).Should().Contain($"{Exposed}:", type).And.NotContain(Hidden, type);
        }

        sdl.Should().NotContain(Hidden).And.NotContain("InternalNote").And.NotContain(Value);
    }

    [Theory]
    [InlineData("{ accounts { nodes { {0} } } }")]
    [InlineData("{ accounts { nodes { name {0} } } }")]
    [InlineData("{ accounts { edges { node { id {0} } } } }")]
    [InlineData("{ account(id: 1) { name {0} } }")]
    [InlineData("{ account(id: 1) { ... on Account { {0} } } }")]
    [InlineData("{ account(id: 1) { ...F } } fragment F on Account { {0} }")]
    [InlineData("{ postings { nodes { amount account { {0} } } } }")]
    [InlineData("{ account(id: 1) { postings { account { name {0} } } } }")]
    [InlineData("{ branches { nodes { accounts { {0} } } } }")]
    [InlineData("{ savingsAccounts { nodes { {0} } } }")]
    [InlineData("mutation { updateAccount(input: { id: 1, balance: 11 }) { account { {0} } } }")]
    [InlineData("""mutation { createAccount(input: { name: "N", balance: 0 }) { account { {0} } } }""")]
    public async Task Selecting_it_is_refused_as_unknown(string template)
    {
        await using var host = await StartAsync();

        await ShouldAnswerAsUnknownAsync(host, template, null, (SpecifiedBy, FieldSelections));
    }

    [Theory]
    [InlineData("""{ accounts(where: { {0}: { eq: "x" } }) { nodes { name } } }""", null)]
    [InlineData("""{ accounts(where: { {0}: { startsWith: "Q" } }) { totalCount } }""", null)]
    [InlineData("""{ accounts(where: { or: [{ name: { eq: "First" } }, { {0}: { neq: null } }] }) { nodes { name } } }""", null)]
    [InlineData("""{ accounts(where: { and: [{ name: { neq: "x" } }, { {0}: { eq: "x" } }] }) { nodes { name } } }""", null)]
    [InlineData("""{ savingsAccounts(where: { {0}: { eq: "x" } }) { nodes { name } } }""", null)]
    [InlineData("""{ postings(where: { account: { {0}: { eq: "x" } } }) { nodes { amount } } }""", null)]
    [InlineData("""{ branches(where: { accounts: { some: { {0}: { eq: "x" } } } }) { nodes { name } } }""", null)]
    [InlineData("""{ branches(where: { accounts: { all: { {0}: { neq: "x" } } } }) { nodes { name } } }""", null)]
    [InlineData("""{ accounts(where: { postings: { some: { account: { {0}: { eq: "x" } } } } }) { nodes { name } } }""", null)]
    [InlineData("{ accounts(order: [{ {0}: ASC }]) { nodes { name } } }", null)]
    [InlineData("{ accounts(order: [{ name: DESC }, { {0}: DESC }]) { nodes { name } } }", null)]
    [InlineData("{ savingsAccounts(order: { {0}: ASC }) { nodes { name } } }", null)]
    [InlineData("query($w: AccountFilterInput) { accounts(where: $w) { nodes { name } } }", """{ "w": { "{0}": { "eq": "x" } } }""", "AccountFilterInput")]
    [InlineData("query($w: PostingFilterInput) { postings(where: $w) { nodes { amount } } }", """{ "w": { "account": { "{0}": { "eq": "x" } } } }""", "AccountReferenceFilterInput")]
    [InlineData("query($o: [AccountSortInput!]) { accounts(order: $o) { nodes { name } } }", """{ "o": [{ "{0}": "ASC" }] }""", "AccountSortInput")]
    public async Task Where_and_order_on_it_are_refused_as_unknown(string template, string? variables, string? type = null)
    {
        await using var host = await StartAsync();

        await ShouldAnswerAsUnknownAsync(host, template, variables, Identity(variables, type));
    }

    [Theory]
    [InlineData("""mutation { createAccount(input: { name: "N", balance: 0, {0}: "x" }) { id } }""", null)]
    [InlineData("""mutation { updateAccount(input: { id: 1, {0}: "x" }) { id } }""", null)]
    [InlineData("""mutation { updateAccount(input: { id: 1, {0}: null }) { id } }""", null)]
    [InlineData("mutation($i: CreateAccountInput!) { createAccount(input: $i) { id } }", """{ "i": { "name": "N", "balance": 0, "{0}": "x" } }""", "CreateAccountInput")]
    [InlineData("mutation($i: UpdateAccountInput!) { updateAccount(input: $i) { id } }", """{ "i": { "id": 1, "{0}": "x" } }""", "UpdateAccountInput")]
    public async Task Mutation_input_naming_it_is_refused(string template, string? variables, string? type = null)
    {
        await using var host = await StartAsync();

        var notes = await NotesAsync(host);
        await ShouldAnswerAsUnknownAsync(host, template, variables, Identity(variables, type), UnchangedAsync, WrittenAsync);
        notes.Should().Equal((1, "Q7X9-01"), (2, "Q7X9-02"));

        // Nothing was written: the hidden and the unknown request were refused before the insert or the update.
        async Task UnchangedAsync() => (await NotesAsync(host)).Should().Equal(notes);

        // The control wrote: the new account, which the step gave its hidden note, or account 1 with its new note.
        async Task WrittenAsync()
        {
            var accounts = await host.InScopeAsync(c => c.Accounts.AsNoTracking().OrderBy(a => a.Id).ToListAsync(Ct));
            if (template.Contains("createAccount", StringComparison.Ordinal))
            {
                accounts.Should().ContainSingle(a => a.Name == "N")
                    .Which.Should().Match<Account>(a => a.Note == "x" && a.InternalNote == NoteOnInsert.Note);
            }
            else
            {
                accounts[0].Note.Should().Be(template.Contains("{0}: null", StringComparison.Ordinal) ? null : "x");
                accounts[0].InternalNote.Should().Be("Q7X9-01");
            }
        }
    }

    [Fact]
    public async Task Mutation_payload_does_not_contain_it()
    {
        await using var plain = await StartAsync(hide: false);
        await using var host = await StartAsync();

        // The control: without the configuration the same mutations, selecting the field as well, answer its values.
        var control = await MutateAsync(plain, $" {Hidden}");
        control.Create.Should().Contain($"\"{Hidden}\":\"{NoteOnInsert.Note}\"");
        control.Update.Should().Contain($"\"{Hidden}\":\"Q7X9-01\"");
        control.PayloadReads.Should().HaveCount(2).And.AllSatisfy(r => r.Should().Contain(s => s.Contains("InternalNote", StringComparison.Ordinal)));

        var (create, update, delete, id, notes, payloadReads) = await MutateAsync(host, string.Empty);

        // The re-reads of the payloads select the visible columns and never the hidden one. The update's own load of
        // the tracked entity, before the payload, may fetch it; it is never output.
        payloadReads.Should().HaveCount(2).And.AllSatisfy(r => r.Should().NotBeEmpty("the payload re-reads the account")
            .And.AllSatisfy(s => s.Should().NotContain("InternalNote"))
            .And.Contain(s => Regex.IsMatch(s, SqlPatterns.IdentifierPattern("Name"))));

        // The step set the hidden property on insert, and the update kept the seeded value; the payloads carry the
        // visible values only.
        notes.Should().Equal((1, "Q7X9-01"), (2, "Q7X9-02"), (id, NoteOnInsert.Note));
        create.Should().Contain("\"name\":\"Created\"").And.Contain("\"note\":\"c\"");
        update.Should().Contain("\"name\":\"First\"").And.Contain("\"note\":\"u\"").And.Contain("\"amount\":5");
        delete.Should().Be("{\"data\":{\"deleteAccount\":{\"id\":" + id.ToString(CultureInfo.InvariantCulture) + "}}}");
        foreach (var body in new[] { create, update, delete })
        {
            body.Should().NotContain(Hidden).And.NotContain("InternalNote").And.NotContain(Value);
        }
    }

    [Theory]
    [InlineData("{ accounts { nodes { id name note balance concurrencyToken{0} } } }")]
    [InlineData("{ account(id: 1) { name note{0} } }")]
    [InlineData("""{ accounts(where: { note: { eq: "n" } }, order: [{ note: ASC }]) { totalCount nodes { name{0} } } }""")]
    [InlineData("{ accounts(first: 1, order: [{ name: DESC }]) { edges { cursor node { name note{0} } } pageInfo { endCursor } } }")]
    [InlineData("{ postings { nodes { amount account { name note{0} } } } }")]
    [InlineData("{ account(id: 1) { name postings { amount account { name concurrencyToken{0} } } } }")]
    [InlineData("{ branches { nodes { name accounts { name note{0} postings { amount } } } } }")]
    public async Task Nested_selection_does_not_select_the_column(string template)
    {
        await using var plain = await StartAsync(hide: false);
        await using var host = await StartAsync();

        // The control: without the configuration the same request, selecting the field as well, selects the column and
        // answers the value.
        var control = await plain.PostAsync(Fill(template, $" {Hidden}"));
        control.Body.Should().Contain(Value).And.NotContain("\"errors\"");
        AccountReads(plain).Should().Contain(s => s.Contains("InternalNote", StringComparison.Ordinal));

        var (status, body) = await host.PostAsync(Fill(template, string.Empty));

        status.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("\"name\":\"First\"").And.NotContain("\"errors\"").And.NotContain(Hidden).And.NotContain(Value);
        Cursors(body).Should().AllSatisfy(c => c.Should().Contain("First").And.NotContain(Hidden).And.NotContain(Value));
        var accounts = AccountReads(host);
        accounts.Should().NotBeEmpty("the request reads accounts");
        accounts.Should().AllSatisfy(s => s.Should().NotContain("InternalNote"));
        accounts.Should().Contain(s => Regex.IsMatch(s, SqlPatterns.IdentifierPattern("Name")), "the account's name is selected");

        // The control: a read of the database itself selects the column.
        var before = host.Commands.Count;
        await host.InScopeAsync(c => c.Accounts.AsNoTracking().ToListAsync(Ct));
        host.Commands.Skip(before).Should().ContainSingle().Which.Should().MatchRegex(SqlPatterns.IdentifierPattern("InternalNote"));
    }

    [Fact]
    public async Task Concurrency_token_field_still_works_for_a_type_with_hidden_properties()
    {
        await using var plain = await LedgerHost.StartAsync();
        await using var host = await StartAsync();
        const string Lookup = "{ account(id: 1) { concurrencyToken } accounts { nodes { concurrencyToken } } }";
        const string Update = "mutation($t: String) { updateAccount(input: { id: 1, balance: 12, concurrencyToken: $t }) { account { concurrencyToken } } }";

        var control = await plain.QueryAsync(Lookup);
        var lookup = await host.QueryAsync(Lookup);

        // The token is the one the account has without the configuration, and an update checks it.
        control.ErrorList.Should().BeEmpty();
        lookup.ErrorList.Should().BeEmpty();
        var token = lookup.Data.GetProperty("account").GetProperty("concurrencyToken").GetString();
        token.Should().NotBeNullOrEmpty().And.Be(control.Data.GetProperty("account").GetProperty("concurrencyToken").GetString());
        lookup.Data.GetProperty("accounts").GetProperty("nodes")[0].GetProperty("concurrencyToken").GetString().Should().Be(token);

        var updated = await host.QueryAsync(Update, new { t = token });
        var stale = await host.PostAsync(Update, new { t = token });

        updated.ErrorList.Should().BeEmpty();
        updated.Data.GetProperty("updateAccount").GetProperty("account").GetProperty("concurrencyToken").GetString()
            .Should().NotBeNullOrEmpty().And.NotBe(token);
        using (var json = JsonDocument.Parse(stale.Body))
        {
            json.RootElement.GetProperty("errors").EnumerateArray().Should().ContainSingle()
                .Which.GetProperty("extensions").GetProperty("code").GetString().Should().Be("PRECONDITION_FAILED", stale.Body);
        }

        stale.Body.Should().NotContain(Hidden).And.NotContain("InternalNote").And.NotContain(Value);
        (await NotesAsync(host)).Should().Contain((1, "Q7X9-01"));
    }

    [Theory]
    [InlineData("{ firstAccount { id name note balance concurrencyToken{0} } }")]
    [InlineData("{ firstAccount { id name note{0} postings { amount } } }")]
    [InlineData("{ allAccounts { id name note{0} } }")]
    [InlineData("{ allAccounts { name note{0} postings { amount account { name note{0} } } } }")]
    [InlineData("{ notedAccounts { nodes { id name note concurrencyToken{0} } } }")]
    [InlineData("{ notedAccounts(order: [{ name: ASC }]) { nodes { name note{0} postings { amount } } } }")]
    [InlineData("mutation { touchAccount { id name note concurrencyToken{0} } }")]
    [InlineData("mutation { touchAccount { name note{0} postings { amount } } }")]
    public async Task Operation_results_do_not_contain_it(string template)
    {
        await using var plain = await StartWithOperationsAsync(hide: false);
        await using var host = await StartWithOperationsAsync(hide: true);

        // The control: without the configuration the same operation, selecting the field as well, answers the value.
        var control = await plain.PostAsync(Fill(template, $" {Hidden}"));
        control.Body.Should().Contain(Value).And.NotContain("\"errors\"");

        var (status, body) = await host.PostAsync(Fill(template, string.Empty));

        status.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("\"name\":\"First\"").And.NotContain("\"errors\"").And.NotContain(Hidden).And.NotContain(Value);
    }

    /// <summary>
    /// Starts a ledger whose new accounts get a hidden note from <see cref="NoteOnInsert"/>.
    /// </summary>
    /// <param name="hide">Whether the configuration hides the note; <see langword="false"/> for a control.</param>
    private static Task<LedgerHost> StartAsync(bool hide = true)
        => LedgerHost.StartAsync(
            model: hide ? m => m.Configure(static r => new ApiConfiguration<LedgerContext>(r).Hide<Account>(a => a.InternalNote)) : null,
            services: s => s.AddScoped<NoteOnInsert>(),
            accounts: a => a.BeforeInsert<NoteOnInsert>());

    // The operations read and filter on the hidden note, as host code may; their results go to the client.
    private static Task<LedgerHost> StartWithOperationsAsync(bool hide)
        => LedgerHost.StartAsync(
            m =>
            {
                m.Function<FirstAccount, NoArgs, Account?>("FirstAccount")
                    .Function<AllAccounts, NoArgs, IReadOnlyList<Account>>("AllAccounts")
                    .Function<NotedAccounts, NoArgs, IQueryable<Account>>("NotedAccounts")
                    .Action<TouchAccount, NoArgs, Account>("TouchAccount");
                if (hide)
                {
                    m.Configure(static r => new ApiConfiguration<LedgerContext>(r).Hide<Account>(a => a.InternalNote));
                }
            },
            [
                new OperationEntry<NoArgs>("FirstAccount", typeof(FirstAccount), null, [], [], true, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("AllAccounts", typeof(AllAccounts), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("NotedAccounts", typeof(NotedAccounts), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("TouchAccount", typeof(TouchAccount), null, [], [], false, _ => NoArgs.Value),
            ],
            s => s.AddScoped<FirstAccount>().AddScoped<AllAccounts>().AddScoped<NotedAccounts>().AddScoped<TouchAccount>());

    /// <summary>
    /// Gives what identifies the error for an unknown input field: in a literal of the document, the specification's
    /// section, and in a variable, which has no section and no code, the input type the variable does not fit.
    /// </summary>
    private static (string Key, string Value) Identity(string? variables, string? type)
        => variables is null ? (SpecifiedBy, InputObjectFieldNames) : ("type", type!);

    /// <summary>
    /// Creates, updates and deletes an account, selecting in the payloads what <paramref name="extra"/> adds to the
    /// visible fields.
    /// </summary>
    /// <returns>
    /// The three bodies, the new account's key, the notes in the database before the delete, and the reads of accounts
    /// that the create's and the update's payloads ran after the write.
    /// </returns>
    private static async Task<(string Create, string Update, string Delete, int Id, List<(int Id, string? Note)> Notes, List<List<string>> PayloadReads)> MutateAsync(
        LedgerHost host,
        string extra)
    {
        var selection = $"id account {{ __typename id name note balance concurrencyToken{extra} postings {{ amount account {{ name note{extra} }} }} }}";
        var before = host.Commands.Count;
        var create = await host.PostAsync($$"""mutation { createAccount(input: { name: "Created", balance: 1, note: "c" }) { {{selection}} } }""");
        var createReads = ReadsAfterWrite(host, before, "INSERT INTO");
        before = host.Commands.Count;
        var update = await host.PostAsync($$"""mutation { updateAccount(input: { id: 1, balance: 11, note: "u" }) { {{selection}} } }""");
        var updateReads = ReadsAfterWrite(host, before, "UPDATE ");
        create.Status.Should().Be(HttpStatusCode.OK);
        update.Status.Should().Be(HttpStatusCode.OK);
        create.Body.Should().NotContain("\"errors\"");
        update.Body.Should().NotContain("\"errors\"");
        using var created = JsonDocument.Parse(create.Body);
        var id = created.RootElement.GetProperty("data").GetProperty("createAccount").GetProperty("id").GetInt32();
        var notes = await NotesAsync(host);
        var delete = await host.PostAsync($"mutation {{ deleteAccount(input: {{ id: {id} }}) {{ id }} }}");
        return (create.Body, update.Body, delete.Body, id, notes, [createReads, updateReads]);
    }

    /// <summary>
    /// Gives the reads of accounts a request ran after its write: those of the payload's re-read.
    /// </summary>
    /// <param name="host">The host.</param>
    /// <param name="before">The number of commands before the request.</param>
    /// <param name="write">The start of the write's SQL.</param>
    private static List<string> ReadsAfterWrite(LedgerHost host, int before, string write)
    {
        var commands = host.Commands.Skip(before).ToList();
        var written = commands.FindLastIndex(c => c.Contains(write, StringComparison.Ordinal));
        written.Should().BeGreaterThanOrEqualTo(0, "the request wrote");
        return [.. commands.Skip(written + 1).Where(c => c.Contains("SELECT", StringComparison.Ordinal) && c.Contains("Accounts", StringComparison.Ordinal))];
    }

    /// <summary>
    /// Gives the commands of a host that read accounts.
    /// </summary>
    private static List<string> AccountReads(LedgerHost host)
        => [.. host.Commands.Where(c => c.Contains("SELECT", StringComparison.Ordinal) && c.Contains("Accounts", StringComparison.Ordinal))];

    private static string Fill(string template, string name) => template.Replace("{0}", name, StringComparison.Ordinal);

    /// <summary>
    /// Gives the variables of a request with the name filled in, or <see langword="null"/> for none.
    /// </summary>
    private static JsonElement? Variables(string? template, string name)
    {
        if (template is null)
        {
            return null;
        }

        using var json = JsonDocument.Parse(Fill(template, name));
        return json.RootElement.Clone();
    }

    /// <summary>
    /// Asserts that a request naming the hidden field is answered as one naming an unknown field: the unknown name gets
    /// one error that <paramref name="identity"/>'s extension identifies, with a message naming it, the hidden name the
    /// same body with the name as typed, and the request with an exposed field instead succeeds.
    /// </summary>
    private static async Task ShouldAnswerAsUnknownAsync(
        LedgerHost host,
        string template,
        string? variables,
        (string Key, string Value) identity,
        Func<Task>? before = null,
        Func<Task>? after = null)
    {
        var hidden = await host.PostAsync(Fill(template, Hidden), Variables(variables, Hidden));
        var unknown = await host.PostAsync(Fill(template, Unknown), Variables(variables, Unknown));
        if (before is not null)
        {
            await before();
        }

        var control = await host.PostAsync(Fill(template, Exposed), Variables(variables, Exposed));

        control.Status.Should().Be(HttpStatusCode.OK, control.Body);
        using (var json = JsonDocument.Parse(control.Body))
        {
            json.RootElement.TryGetProperty("errors", out _).Should().BeFalse(control.Body);
            json.RootElement.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Object, control.Body);
        }

        if (after is not null)
        {
            await after();
        }

        using (var json = JsonDocument.Parse(unknown.Body))
        {
            var error = json.RootElement.GetProperty("errors").EnumerateArray().Should().ContainSingle().Which;
            var extensions = error.GetProperty("extensions");
            extensions.GetProperty(identity.Key).GetString().Should().Be(identity.Value, unknown.Body);
            extensions.TryGetProperty("code", out _).Should().BeFalse(unknown.Body);
            error.GetProperty("message").GetString().Should().Contain($"`{Unknown}` does not exist");
        }

        hidden.Status.Should().Be(unknown.Status);
        hidden.Body.Replace(Hidden, Unknown, StringComparison.Ordinal).Should().Be(unknown.Body);
        hidden.Body.Should().NotContain("InternalNote").And.NotContain(Value);
    }

    /// <summary>
    /// Gives the type definition that starts with <paramref name="start"/> in an SDL document, up to its closing brace.
    /// </summary>
    private static string TypeOf(string sdl, string start)
    {
        var at = sdl.IndexOf(start, StringComparison.Ordinal);
        at.Should().BeGreaterThanOrEqualTo(0, start);
        return sdl[at..(sdl.IndexOf('}', at) + 1)];
    }

    /// <summary>
    /// Gives every cursor in a response body, decoded.
    /// </summary>
    private static List<string> Cursors(string body)
    {
        var cursors = new List<string>();
        using var json = JsonDocument.Parse(body);
        Collect(json.RootElement);
        return cursors;

        void Collect(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var member in element.EnumerateObject())
                {
                    if (member.Name is "cursor" or "endCursor" && member.Value.ValueKind == JsonValueKind.String)
                    {
                        cursors.Add(Decode(member.Value.GetString()!));
                    }
                    else
                    {
                        Collect(member.Value);
                    }
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item);
                }
            }
        }
    }

    private static string Decode(string cursor)
    {
        var base64 = cursor.Replace('-', '+').Replace('_', '/');
        return Encoding.UTF8.GetString(Convert.FromBase64String(base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=')));
    }

    private static Task<List<(int Id, string? Note)>> NotesAsync(LedgerHost host)
        => host.InScopeAsync(async c => (await c.Accounts.AsNoTracking().OrderBy(a => a.Id).Select(a => new { a.Id, a.InternalNote }).ToListAsync(Ct))
            .ConvertAll(a => (a.Id, a.InternalNote)));

    /// <summary>
    /// Sets the hidden note of every new account, as a host sets a hidden property no client may write.
    /// </summary>
    public sealed class NoteOnInsert : IBeforeInsert<Account>
    {
        /// <summary>
        /// The note a new account gets.
        /// </summary>
        public const string Note = "Q7X9-NEW";

        /// <inheritdoc />
        public ValueTask<HookResult> BeforeInsert(Account item, WriteContext<Account> context)
        {
            item.InternalNote = Note;
            return ValueTask.FromResult(HookResult.Continue);
        }
    }

    /// <summary>
    /// A composable function over the accounts with a hidden note.
    /// </summary>
    public sealed class NotedAccounts : IFunction<NoArgs, IQueryable<Account>>
    {
        /// <inheritdoc />
        public IQueryable<Account> Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<Account>().Where(a => a.InternalNote!.StartsWith(Value));
    }

    /// <summary>
    /// Reads the first account through <c>ctx.Db</c>, sees its note and returns it.
    /// </summary>
    public sealed class TouchAccount : IAction<NoArgs, Account>
    {
        /// <inheritdoc />
        public async ValueTask<ApiResult<Account>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var account = await context.Db.Set<Account>().OrderBy(a => a.Id).FirstAsync(cancellationToken);
            return account.InternalNote!.StartsWith(Value, StringComparison.Ordinal)
                ? account
                : new Problem(ProblemKind.Invalid, "The action did not see the note.");
        }
    }
}
