using Microsoft.AspNetCore.Http;
using Microsoft.OData;
using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Writes entities as OData JSON with the asynchronous writer: a feed or a single resource, with
/// <c>@odata.context</c>, holding only the given properties, read with the descriptors' typed getters. Each entity
/// read with a concurrency token carries its ETag as <c>@odata.etag</c>, whether or not the token's properties are
/// selected. Expanded entities are written with their navigations nested, from the projection's objects.
/// </summary>
internal static class ResourceWriter
{
    /// <summary>
    /// Writes a feed with status <c>200</c>.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="http">The request; its response must not have started.</param>
    /// <param name="schema">The EDM model.</param>
    /// <param name="uri">The request's parsed URI, from which the context URL is made.</param>
    /// <param name="set">The entity set the entities belong to.</param>
    /// <param name="properties">The properties to write: the selected ones and the key.</param>
    /// <param name="items">The entities, each with its concurrency token, or none when the set has none.</param>
    /// <param name="count">The total number of entities for <c>@odata.count</c>, or <see langword="null"/> to leave it out.</param>
    /// <param name="nextLink">The link to the next page, or <see langword="null"/> when this is the last.</param>
    /// <returns>A task that completes when the feed is written.</returns>
    internal static async Task WriteFeedAsync<T>(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        IEdmEntitySetBase set,
        IReadOnlyList<ODataProperty<T>> properties,
        IReadOnlyList<Versioned<T>> items,
        long? count = null,
        Uri? nextLink = null)
        where T : class
    {
        http.Response.StatusCode = StatusCodes.Status200OK;
        var messageWriter = CreateWriter(http, schema, uri);
        await using (messageWriter.ConfigureAwait(false))
        {
            var writer = await messageWriter.CreateODataResourceSetWriterAsync(set, set.EntityType).ConfigureAwait(false);
            await writer.WriteStartAsync(new ODataResourceSet { Count = count, NextPageLink = nextLink }).ConfigureAwait(false);
            foreach (var item in items)
            {
                await writer.WriteStartAsync(Resource(item, properties)).ConfigureAwait(false);
                await writer.WriteEndAsync().ConfigureAwait(false);
            }

            await writer.WriteEndAsync().ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes a single entity, with status <c>200</c> unless another is given, and its ETag in the <c>ETag</c> header
    /// when it has a concurrency token.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="http">The request; its response must not have started.</param>
    /// <param name="schema">The EDM model.</param>
    /// <param name="uri">The request's parsed URI, from which the context URL is made.</param>
    /// <param name="set">The entity set the entity belongs to.</param>
    /// <param name="properties">The properties to write: the selected ones and the key.</param>
    /// <param name="item">The entity, with its concurrency token, or none when the set has none.</param>
    /// <param name="status">The status code.</param>
    /// <returns>A task that completes when the entity is written.</returns>
    internal static async Task WriteEntityAsync<T>(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        IEdmEntitySetBase set,
        IReadOnlyList<ODataProperty<T>> properties,
        Versioned<T> item,
        int status = StatusCodes.Status200OK)
        where T : class
    {
        http.Response.StatusCode = status;
        if (item.Token is { } token)
        {
            http.Response.Headers.ETag = ETags.Format(token);
        }

        var messageWriter = CreateWriter(http, schema, uri);
        await using (messageWriter.ConfigureAwait(false))
        {
            var writer = await messageWriter.CreateODataResourceWriterAsync(set, set.EntityType).ConfigureAwait(false);
            await writer.WriteStartAsync(Resource(item, properties)).ConfigureAwait(false);
            await writer.WriteEndAsync().ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes a feed of entities with their expanded navigations, with status <c>200</c>.
    /// </summary>
    /// <param name="http">The request; its response must not have started.</param>
    /// <param name="schema">The EDM model.</param>
    /// <param name="uri">The request's parsed URI, from which the context URL is made.</param>
    /// <param name="root">What to write of the top-level entities and their expansions.</param>
    /// <param name="items">The entities, as the projection built them, each with its token attached when versioned.</param>
    /// <param name="count">The total number of entities for <c>@odata.count</c>, or <see langword="null"/> to leave it out.</param>
    /// <param name="nextLink">The link to the next page, or <see langword="null"/> when this is the last.</param>
    /// <param name="pages">The pages of the expanded collections, planned for the entities (<see cref="ExpandPages.Plan"/>).</param>
    /// <returns>A task that completes when the feed is written.</returns>
    internal static async Task WriteExpandedFeedAsync(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        ExpandLevel root,
        IReadOnlyList<object> items,
        long? count,
        Uri? nextLink,
        ExpandPages pages)
    {
        http.Response.StatusCode = StatusCodes.Status200OK;
        var messageWriter = CreateWriter(http, schema, uri);
        await using (messageWriter.ConfigureAwait(false))
        {
            var writer = await messageWriter.CreateODataResourceSetWriterAsync(root.EdmSet, root.EdmSet.EntityType).ConfigureAwait(false);
            await writer.WriteStartAsync(new ODataResourceSet { Count = count, NextPageLink = nextLink }).ConfigureAwait(false);
            foreach (var item in items)
            {
                await WriteExpandedAsync(writer, root, item, pages).ConfigureAwait(false);
            }

            await writer.WriteEndAsync().ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes a single entity with its expanded navigations, with status <c>200</c>, and its ETag in the <c>ETag</c>
    /// header when it was read with its concurrency token.
    /// </summary>
    /// <param name="http">The request; its response must not have started.</param>
    /// <param name="schema">The EDM model.</param>
    /// <param name="uri">The request's parsed URI, from which the context URL is made.</param>
    /// <param name="root">What to write of the entity and its expansions.</param>
    /// <param name="item">The entity, as the projection built it, with its token attached when versioned.</param>
    /// <param name="pages">The pages of the expanded collections, planned for the entity (<see cref="ExpandPages.Plan"/>).</param>
    /// <returns>A task that completes when the entity is written.</returns>
    internal static async Task WriteExpandedEntityAsync(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        ExpandLevel root,
        object item,
        ExpandPages pages)
    {
        http.Response.StatusCode = StatusCodes.Status200OK;
        if (ETagOf(root, item) is { } etag)
        {
            http.Response.Headers.ETag = etag;
        }

        var messageWriter = CreateWriter(http, schema, uri);
        await using (messageWriter.ConfigureAwait(false))
        {
            var writer = await messageWriter.CreateODataResourceWriterAsync(root.EdmSet, root.EdmSet.EntityType).ConfigureAwait(false);
            await WriteExpandedAsync(writer, root, item, pages).ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes a single primitive or enum value with status <c>200</c>, as a property response:
    /// <c>{"@odata.context": "…/$metadata#Edm.Int32", "value": 2}</c>.
    /// </summary>
    /// <param name="http">The request; its response must not have started.</param>
    /// <param name="schema">The EDM model.</param>
    /// <param name="uri">The request's parsed URI, from which the context URL is made.</param>
    /// <param name="value">The value, not <see langword="null"/>.</param>
    /// <returns>A task that completes when the value is written.</returns>
    internal static async Task WriteValueAsync(HttpContext http, ODataSchema schema, ODataUri uri, object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        http.Response.StatusCode = StatusCodes.Status200OK;
        var messageWriter = CreateWriter(http, schema, uri);
        await using (messageWriter.ConfigureAwait(false))
        {
            await messageWriter.WritePropertyAsync(new ODataProperty { Name = "value", Value = Value(value) }).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Gives a property value as the OData library writes it: an enum as an <see cref="ODataEnumValue"/>, anything
    /// else as it is.
    /// </summary>
    /// <param name="value">The value, as the property's getter gives it.</param>
    /// <returns>The value for the OData library.</returns>
    internal static object? Value(object? value) => value switch
    {
        // An enum is written by member name; a flags combination as the names separated by commas.
        Enum member => new ODataEnumValue(member.ToString().Replace(", ", ",", StringComparison.Ordinal)),
        _ => value,
    };

    private static ODataMessageWriter CreateWriter(HttpContext http, ODataSchema schema, ODataUri uri)
    {
        var settings = new ODataMessageWriterSettings
        {
            EnableMessageStreamDisposal = false,
            Version = ODataVersion.V4,
            BaseUri = uri.ServiceRoot,
            ODataUri = uri,
        };
        settings.SetContentType(ODataFormat.Json);
        return new ODataMessageWriter(new ODataHttpResponseMessage(http.Response), settings, schema.Model);
    }

    /// <summary>
    /// Writes one entity of a level: its properties and ETag, then each expanded navigation as a nested resource info
    /// holding a resource set with its page and next link, a resource, or <see langword="null"/> for a reference with
    /// no visible target.
    /// </summary>
    private static async Task WriteExpandedAsync(ODataWriter writer, ExpandLevel level, object item, ExpandPages pages)
    {
        await writer.WriteStartAsync(new ODataResource
        {
            Properties = [.. level.Properties.Select(p => new ODataProperty { Name = p.Name, Value = Value(p.Get(item)) })],
            ETag = ETagOf(level, item),
        }).ConfigureAwait(false);
        foreach (var branch in level.Branches)
        {
            await writer.WriteStartAsync(new ODataNestedResourceInfo { Name = branch.Name, IsCollection = branch.IsCollection }).ConfigureAwait(false);
            if (branch.IsCollection)
            {
                var page = pages.Find(item, branch);
                await writer.WriteStartAsync(new ODataResourceSet { Count = CountTable.Find(item, branch.Name), NextPageLink = page.Next }).ConfigureAwait(false);
                foreach (var child in page.Children)
                {
                    await WriteExpandedAsync(writer, branch.Child, child, pages).ConfigureAwait(false);
                }

                await writer.WriteEndAsync().ConfigureAwait(false);
            }
            else if (branch.Get(item) is { } value)
            {
                await WriteExpandedAsync(writer, branch.Child, value, pages).ConfigureAwait(false);
            }
            else
            {
                await writer.WriteStartAsync((ODataResource?)null).ConfigureAwait(false);
                await writer.WriteEndAsync().ConfigureAwait(false);
            }

            await writer.WriteEndAsync().ConfigureAwait(false);
        }

        await writer.WriteEndAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Gives the ETag of an entity a projection read with its concurrency token, which Core attached to it.
    /// </summary>
    private static string? ETagOf(ExpandLevel level, object item)
        => level.Versioned && TokenTable.Find(item) is { } token ? ETags.Format(token) : null;

    private static ODataResource Resource<T>(Versioned<T> item, IReadOnlyList<ODataProperty<T>> properties)
        where T : class
        => new()
        {
            Properties = [.. properties.Select(p => new ODataProperty { Name = p.Name, Value = Value(p.Get(item.Item)) })],
            ETag = item.Token is { } token ? ETags.Format(token) : null,
        };
}
