using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace LittleMonkeyGene.Testing.Hosting;

/// <summary>
/// The answer to one GraphQL request.
/// </summary>
/// <param name="Status">The HTTP status code.</param>
/// <param name="Data">The <c>data</c> member, or an undefined element when there is none.</param>
/// <param name="Errors">The <c>errors</c> member, or an undefined element when there is none.</param>
public sealed record GraphQLResponse(HttpStatusCode Status, JsonElement Data, JsonElement Errors)
{
    /// <summary>
    /// Gets the errors, none when the response has no <c>errors</c> member.
    /// </summary>
    public IReadOnlyList<JsonElement> ErrorList
        => Errors.ValueKind == JsonValueKind.Array ? [.. Errors.EnumerateArray()] : [];

    /// <summary>
    /// Gets the <c>extensions.code</c> of every error, in order; <see langword="null"/> for an error without one.
    /// </summary>
    public IReadOnlyList<string?> ErrorCodes
        => [.. ErrorList.Select(e => e.TryGetProperty("extensions", out var x) && x.TryGetProperty("code", out var c) ? c.GetString() : null)];
}

/// <summary>
/// Posts GraphQL requests to the sample's endpoint, or to an endpoint at another path.
/// </summary>
public static class GraphQLClient
{
    /// <summary>
    /// The path of the sample's GraphQL endpoint.
    /// </summary>
    public const string Path = "/graphql";

    /// <summary>
    /// Posts a query and reads the answer.
    /// </summary>
    /// <param name="client">The client.</param>
    /// <param name="query">The GraphQL document.</param>
    /// <param name="variables">The variables, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The status, <c>data</c> and <c>errors</c>.</returns>
    public static Task<GraphQLResponse> QueryAsync(
        this HttpClient client,
        string query,
        object? variables = null,
        CancellationToken cancellationToken = default)
        => client.QueryAtAsync(Path, query, variables, cancellationToken);

    /// <summary>
    /// Posts a query to the GraphQL endpoint at a path of the client's host and reads the answer.
    /// </summary>
    /// <param name="client">The client.</param>
    /// <param name="path">The endpoint's path, for example <c>/store/graphql</c>.</param>
    /// <param name="query">The GraphQL document.</param>
    /// <param name="variables">The variables, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The status, <c>data</c> and <c>errors</c>.</returns>
    public static async Task<GraphQLResponse> QueryAtAsync(
        this HttpClient client,
        string path,
        string query,
        object? variables = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync(path, new { query, variables }, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        return new GraphQLResponse(
            response.StatusCode,
            root.TryGetProperty("data", out var data) ? data.Clone() : default,
            root.TryGetProperty("errors", out var errors) ? errors.Clone() : default);
    }
}
