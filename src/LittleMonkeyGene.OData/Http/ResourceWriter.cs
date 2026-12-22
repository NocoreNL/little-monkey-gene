using System.Collections;
using Microsoft.AspNetCore.Http;
using Microsoft.OData;
using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Writes entities as OData JSON with the asynchronous writer: a feed or a single resource, with
/// <c>@odata.context</c>, holding only the given properties, read with the descriptors' typed getters. Each entity
/// read with a concurrency token carries its ETag as <c>@odata.etag</c>, whether or not the token's properties are
/// selected. Expanded entities are written with their navigations nested, from the projection's objects. The value
/// results of functions are written as properties, collections and complex resources.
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
    internal static Task WriteFeedAsync<T>(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        IEdmEntitySetBase set,
        IReadOnlyList<EntityProperty<T>> properties,
        IReadOnlyList<Versioned<T>> items,
        long? count = null,
        Uri? nextLink = null)
        where T : class
    {
        return WriteSetAsync(
            http,
            schema,
            uri,
            set,
            count,
            nextLink,
            async writer =>
            {
                foreach (var item in items)
                {
                    await writer.WriteStartAsync(Resource(item, properties)).ConfigureAwait(false);
                    await writer.WriteEndAsync().ConfigureAwait(false);
                }
            });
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
    internal static Task WriteEntityAsync<T>(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        IEdmEntitySetBase set,
        IReadOnlyList<EntityProperty<T>> properties,
        Versioned<T> item,
        int status = StatusCodes.Status200OK)
        where T : class
    {
        return WriteSingleAsync(
            http,
            schema,
            uri,
            set,
            status,
            item.Token is { } token ? ETags.Format(token) : null,
            async writer =>
            {
                await writer.WriteStartAsync(Resource(item, properties)).ConfigureAwait(false);
                await writer.WriteEndAsync().ConfigureAwait(false);
            });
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
    internal static Task WriteExpandedFeedAsync(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        ExpandLevel root,
        IReadOnlyList<object> items,
        long? count,
        Uri? nextLink,
        ExpandPages pages)
    {
        return WriteSetAsync(
            http,
            schema,
            uri,
            root.EdmSet,
            count,
            nextLink,
            async writer =>
            {
                foreach (var item in items)
                {
                    await WriteExpandedAsync(writer, root, item, pages).ConfigureAwait(false);
                }
            });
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
    internal static Task WriteExpandedEntityAsync(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        ExpandLevel root,
        object item,
        ExpandPages pages)
    {
        return WriteSingleAsync(
            http,
            schema,
            uri,
            root.EdmSet,
            StatusCodes.Status200OK,
            ETagOf(root, item),
            writer => WriteExpandedAsync(writer, root, item, pages));
    }

    /// <summary>
    /// Writes the value result of a function with status <c>200</c>, or <c>204</c> when it is <see langword="null"/>: a
    /// primitive or enum as a property response (<c>{"@odata.context": "…#Edm.Int32", "value": 2}</c>), a complex value
    /// as a resource read through its record's getters, and a collection of either as a collection or a resource set.
    /// </summary>
    /// <param name="request">The request; its response must not have started.</param>
    /// <param name="type">The EDM type of the value: the function's return type.</param>
    /// <param name="value">The value.</param>
    /// <param name="cancellationToken">Signals cancellation of the request.</param>
    /// <returns>A task that completes when the value is written.</returns>
    /// <exception cref="InvalidOperationException">A complex type of the value has no record in the schema.</exception>
    internal static async Task WriteValueAsync(
        ODataRequest request,
        IEdmTypeReference type,
        object? value,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(type);
        var http = request.Http;
        if (value is null)
        {
            // A value that is null has no representation: OData answers it with 204.
            ODataResponses.NoContent(http.Response);
            return;
        }

        http.Response.StatusCode = StatusCodes.Status200OK;
        var schema = request.Schema;
        var messageWriter = CreateWriter(http, schema, request.ParsedUri());
        await using (messageWriter.ConfigureAwait(false))
        {
            if (type.IsCollection())
            {
                var element = type.AsCollection().ElementType();
                if (element.IsComplex())
                {
                    var complex = element.AsComplex().ComplexDefinition();
                    var writer = await messageWriter.CreateODataResourceSetWriterAsync(null, complex).ConfigureAwait(false);
                    await writer.WriteStartAsync(new ODataResourceSet()).ConfigureAwait(false);
                    foreach (var item in (IEnumerable)value)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await WriteComplexAsync(writer, schema, complex, item).ConfigureAwait(false);
                    }

                    await writer.WriteEndAsync().ConfigureAwait(false);
                    await writer.FlushAsync().ConfigureAwait(false);
                }
                else
                {
                    var writer = await messageWriter.CreateODataCollectionWriterAsync(element).ConfigureAwait(false);
                    await writer.WriteStartAsync(new ODataCollectionStart()).ConfigureAwait(false);
                    foreach (var item in (IEnumerable)value)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await writer.WriteItemAsync(Value(item)).ConfigureAwait(false);
                    }

                    await writer.WriteEndAsync().ConfigureAwait(false);
                    await writer.FlushAsync().ConfigureAwait(false);
                }
            }
            else if (type.IsComplex())
            {
                var complex = type.AsComplex().ComplexDefinition();
                var writer = await messageWriter.CreateODataResourceWriterAsync(null, complex).ConfigureAwait(false);
                await WriteComplexAsync(writer, schema, complex, value).ConfigureAwait(false);
                await writer.FlushAsync().ConfigureAwait(false);
            }
            else
            {
                await messageWriter.WritePropertyAsync(new ODataProperty { Name = "value", Value = Value(value) }).ConfigureAwait(false);
            }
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

    /// <summary>
    /// Writes a feed with status <c>200</c>: the set's resource set writer with <c>@odata.count</c> and the next link,
    /// around the items the caller writes.
    /// </summary>
    /// <param name="http">The request; its response must not have started.</param>
    /// <param name="schema">The EDM model.</param>
    /// <param name="uri">The request's parsed URI, from which the context URL is made.</param>
    /// <param name="set">The entity set the entities belong to.</param>
    /// <param name="count">The total number of entities for <c>@odata.count</c>, or <see langword="null"/> to leave it out.</param>
    /// <param name="next">The link to the next page, or <see langword="null"/> when this is the last.</param>
    /// <param name="items">Writes the entities, each complete, on the resource set writer.</param>
    /// <returns>A task that completes when the feed is written.</returns>
    private static async Task WriteSetAsync(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        IEdmEntitySetBase set,
        long? count,
        Uri? next,
        Func<ODataWriter, Task> items)
    {
        http.Response.StatusCode = StatusCodes.Status200OK;
        var messageWriter = CreateWriter(http, schema, uri);
        await using (messageWriter.ConfigureAwait(false))
        {
            var writer = await messageWriter.CreateODataResourceSetWriterAsync(set, set.EntityType).ConfigureAwait(false);
            await writer.WriteStartAsync(new ODataResourceSet { Count = count, NextPageLink = next }).ConfigureAwait(false);
            await items(writer).ConfigureAwait(false);
            await writer.WriteEndAsync().ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes a single entity with the given status, and its ETag in the <c>ETag</c> header when it has one.
    /// </summary>
    /// <param name="http">The request; its response must not have started.</param>
    /// <param name="schema">The EDM model.</param>
    /// <param name="uri">The request's parsed URI, from which the context URL is made.</param>
    /// <param name="set">The entity set the entity belongs to.</param>
    /// <param name="status">The status code.</param>
    /// <param name="etag">The formatted ETag, or <see langword="null"/> for none.</param>
    /// <param name="item">Writes the entity, complete, on the resource writer.</param>
    /// <returns>A task that completes when the entity is written.</returns>
    private static async Task WriteSingleAsync(
        HttpContext http,
        ODataSchema schema,
        ODataUri uri,
        IEdmEntitySetBase set,
        int status,
        string? etag,
        Func<ODataWriter, Task> item)
    {
        http.Response.StatusCode = status;
        if (etag is not null)
        {
            http.Response.Headers.ETag = etag;
        }

        var messageWriter = CreateWriter(http, schema, uri);
        await using (messageWriter.ConfigureAwait(false))
        {
            var writer = await messageWriter.CreateODataResourceWriterAsync(set, set.EntityType).ConfigureAwait(false);
            await item(writer).ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
    }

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
    /// Writes one complex value, or <see langword="null"/>, read through the getters of its record: scalars and
    /// collections of scalars as properties, members that are records as nested resources or resource sets.
    /// </summary>
    private static async Task WriteComplexAsync(ODataWriter writer, ODataSchema schema, IEdmComplexType type, object? value)
    {
        if (value is null)
        {
            await writer.WriteStartAsync((ODataResource?)null).ConfigureAwait(false);
            await writer.WriteEndAsync().ConfigureAwait(false);
            return;
        }

        var record = schema.FindRecord(type)
            ?? throw new InvalidOperationException($"The complex type '{type.FullName()}' has no record.");
        var properties = new List<ODataProperty>();
        var nested = new List<(RecordMember Member, IEdmComplexType Type, object Value)>();
        for (var i = 0; i < record.Members.Count; i++)
        {
            var member = record.Members[i];
            var memberValue = record.Read(value, i);
            var memberType = type.FindProperty(member.Name)?.Type
                ?? throw new InvalidOperationException($"The complex type '{type.FullName()}' has no property '{member.Name}'.");
            if (memberValue is null && member.IsCollection)
            {
                // A null collection is written as an empty one: the EDM declares collections, not their absence.
                memberValue = Array.Empty<object>();
            }

            if (memberValue is null)
            {
                properties.Add(new ODataProperty { Name = member.Name, Value = null });
            }
            else if (member.RecordType is not null)
            {
                var complex = (member.IsCollection ? memberType.AsCollection().ElementType() : memberType).AsComplex().ComplexDefinition();
                nested.Add((member, complex, memberValue));
            }
            else if (member.IsCollection)
            {
                var items = new List<object?>();
                foreach (var item in (IEnumerable)memberValue)
                {
                    items.Add(Value(item));
                }

                properties.Add(new ODataProperty { Name = member.Name, Value = new ODataCollectionValue { Items = items } });
            }
            else
            {
                properties.Add(new ODataProperty { Name = member.Name, Value = Value(memberValue) });
            }
        }

        await writer.WriteStartAsync(new ODataResource { Properties = properties }).ConfigureAwait(false);
        foreach (var (member, complex, memberValue) in nested)
        {
            await writer.WriteStartAsync(new ODataNestedResourceInfo { Name = member.Name, IsCollection = member.IsCollection }).ConfigureAwait(false);
            if (member.IsCollection)
            {
                await writer.WriteStartAsync(new ODataResourceSet()).ConfigureAwait(false);
                foreach (var item in (IEnumerable)memberValue)
                {
                    await WriteComplexAsync(writer, schema, complex, item).ConfigureAwait(false);
                }

                await writer.WriteEndAsync().ConfigureAwait(false);
            }
            else
            {
                await WriteComplexAsync(writer, schema, complex, memberValue).ConfigureAwait(false);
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

    private static ODataResource Resource<T>(Versioned<T> item, IReadOnlyList<EntityProperty<T>> properties)
        where T : class
        => new()
        {
            Properties = [.. properties.Select(p => new ODataProperty { Name = p.Name, Value = Value(p.Get(item.Item)) })],
            ETag = item.Token is { } token ? ETags.Format(token) : null,
        };
}
