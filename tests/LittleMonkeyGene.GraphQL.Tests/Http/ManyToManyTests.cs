using System.Linq.Expressions;
using System.Text.Json;
using LittleMonkeyGene.GraphQL.Tests.Models;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// Serves <see cref="BlogContext"/>, whose articles and topics are related many-to-many through skip navigations, and
/// checks that projecting and filtering through them applies the target's filters and read authorization, as through
/// any other collection.
/// </summary>
/// <remarks>
/// The data: "Intro" has the topics "news" and the hidden "secret"; "Deep dive" has only "secret"; "Notes" has
/// "news" and "howto"; the draft "Draft" (hidden by its filter) has "howto"; "Bare" has none.
/// </remarks>
public sealed partial class ManyToManyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Skip_navigations_are_in_the_schema_without_warnings()
    {
        await using var host = await StartAsync();

        var sdl = await host.Client.GetStringAsync(GraphQLClient.Path + "?sdl", Ct);

        var flat = Whitespace().Replace(sdl, " ");
        flat.Should().Contain("topics: [Topic!]!").And.Contain("articles: [Article!]!");
        host.Logs.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning, "the join entity has no CLR type of its own and is not reported");
    }

    [Fact]
    public async Task Projecting_through_a_skip_navigation_applies_the_targets_filter_in_both_directions()
    {
        await using var host = await StartAsync();

        var articles = await host.Client.QueryAsync(
            "{ articles(order: { id: ASC }) { nodes { title topics { name } } } }", cancellationToken: Ct);
        var topics = await host.Client.QueryAsync(
            "{ topics(order: { id: ASC }) { nodes { name articles { title } } } }", cancellationToken: Ct);

        articles.ErrorList.Should().BeEmpty();
        Shape(articles.Data, "articles", "title", "topics", "name").Should().Equal(
            "Intro: news", "Deep dive: ", "Notes: howto, news", "Bare: ");
        topics.ErrorList.Should().BeEmpty();
        Shape(topics.Data, "topics", "name", "articles", "title").Should().Equal(
            "news: Intro, Notes", "howto: Notes");
    }

    [Theory]
    [InlineData("""{ topics: { some: { name: { eq: "secret" } } } }""", new string[0])]
    [InlineData("""{ topics: { some: { name: { eq: "news" } } } }""", new[] { "Intro", "Notes" })]
    [InlineData("""{ topics: { some: {} } }""", new[] { "Intro", "Notes" })]
    [InlineData("""{ topics: { none: {} } }""", new[] { "Deep dive", "Bare" })]
    [InlineData("""{ topics: { all: { name: { eq: "news" } } } }""", new[] { "Intro", "Deep dive", "Bare" })]
    public async Task Filtering_through_a_skip_navigation_sees_only_visible_targets(string where, string[] expected)
    {
        await using var host = await StartAsync();

        var response = await host.Client.QueryAsync(
            $"{{ articles(where: {where}, order: {{ id: ASC }}) {{ nodes {{ title }} }} }}", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Titles(response.Data).Should().Equal(expected);
    }

    [Fact]
    public async Task Filtering_topics_through_their_articles_skips_the_draft()
    {
        await using var host = await StartAsync();

        // "howto" is on Notes and on the draft; only the draft has the title "Draft".
        var response = await host.Client.QueryAsync(
            """{ topics(where: { articles: { some: { title: { eq: "Draft" } } } }) { nodes { name } } }""", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("topics").GetProperty("nodes").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("articles { nodes { title topics { name } } }")]
    [InlineData("""articles(where: { topics: { some: { name: { eq: "news" } } } }) { nodes { title } }""")]
    [InlineData("""articles(where: { topics: { none: {} } }) { nodes { title } }""")]
    public async Task A_denied_target_reached_through_a_skip_navigation_nulls_the_root_field(string field)
    {
        await using var host = await StartAsync(denyTopics: true);

        var response = await host.Client.QueryAsync(
            "{ " + field + " sibling: articles(order: { id: ASC }) { nodes { title } } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHENTICATED");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("Topics are denied by the test.");
        response.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("articles");
        response.Data.GetProperty("articles").ValueKind.Should().Be(JsonValueKind.Null);
        Titles(response.Data, "sibling").Should().Equal("Intro", "Deep dive", "Notes", "Bare");
    }

    private static List<string> Titles(JsonElement data, string field = "articles")
        => [.. data.GetProperty(field).GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("title").GetString()!)];

    private static List<string> Shape(JsonElement data, string root, string name, string collection, string childName)
    {
        static string Children(JsonElement node, string collection, string childName)
            => string.Join(", ", node.GetProperty(collection).EnumerateArray().Select(c => c.GetProperty(childName).GetString()).Order(StringComparer.Ordinal));

        return data.GetProperty(root).GetProperty("nodes").EnumerateArray()
            .Select(n => n.GetProperty(name).GetString() + ": " + Children(n, collection, childName))
            .ToList();
    }

    private static async Task<BlogHost> StartAsync(bool denyTopics = false)
    {
        var db = await TestDatabase.CreateAsync(Ct);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var logs = new LogCollector();
        builder.Logging.AddProvider(logs);
        builder.Services.AddSingleton(new ApiModelBuilder()
            .Entity<Article>("Articles", e => e.Filter<DraftHidden>())
            .Entity<Topic>("Topics", e =>
            {
                e.Filter<HiddenTopicHidden>();
                if (denyTopics)
                {
                    e.Authorize<DenyTopics>();
                }
            })
            .Collection<Article, Topic>("Topics", parent => parent.Topics)
            .Collection<Topic, Article>("Articles", parent => parent.Articles)
            .Build());
        builder.Services.AddScoped<DraftHidden>().AddScoped<HiddenTopicHidden>().AddScoped<DenyTopics>();
        builder.Services.AddInProcessApi<BlogContext>();
        builder.Services.AddDbContext<BlogContext>(o => db.Use(o));
        builder.Services.AddGraphQLApi<BlogContext>(() => BlogGraphQL.Entries).DisableIntrospection(false);
        var app = builder.Build();
        app.MapGraphQLApi<BlogContext>("graphql");
        try
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<BlogContext>();
                await context.Database.EnsureCreatedAsync(Ct);
                var news = new Topic { Id = 1, Name = "news" };
                var secret = new Topic { Id = 2, Name = "secret", Hidden = true };
                var howto = new Topic { Id = 3, Name = "howto" };
                context.Articles.AddRange(
                    new Article { Id = 1, Title = "Intro", Topics = [news, secret] },
                    new Article { Id = 2, Title = "Deep dive", Topics = [secret] },
                    new Article { Id = 3, Title = "Notes", Topics = [news, howto] },
                    new Article { Id = 4, Title = "Draft", Draft = true, Topics = [howto] },
                    new Article { Id = 5, Title = "Bare" });
                await context.SaveChangesAsync(Ct);
                await db.ResetKeySequencesAsync(context, Ct);
            }

            await app.StartAsync(Ct);
        }
        catch
        {
            await app.DisposeAsync();
            await db.DisposeAsync();
            throw;
        }

        return new BlogHost(app, db, logs);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s+")]
    private static partial System.Text.RegularExpressions.Regex Whitespace();

    /// <summary>
    /// Hides draft articles.
    /// </summary>
    public sealed class DraftHidden : IFilter<Article>
    {
        public Expression<Func<Article, bool>> Filter(ReadContext context) => a => !a.Draft;
    }

    /// <summary>
    /// Hides hidden topics.
    /// </summary>
    public sealed class HiddenTopicHidden : IFilter<Topic>
    {
        public Expression<Func<Topic, bool>> Filter(ReadContext context) => t => !t.Hidden;
    }

    /// <summary>
    /// Denies every read of topics.
    /// </summary>
    public sealed class DenyTopics : IAuthorize<Topic>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => HookResult.Reject(ProblemKind.Forbidden, "Topics are denied by the test.");
    }

    private sealed class BlogHost(WebApplication app, TestDatabase db, LogCollector logs) : IAsyncDisposable
    {
        public HttpClient Client { get; } = app.GetTestClient();

        public LogCollector Logs => logs;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
            await db.DisposeAsync();
        }
    }
}
