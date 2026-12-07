using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using Microsoft.OData;
using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Reads the body of an insert or an update, an OData JSON resource, with the asynchronous reader: into a new entity
/// with the descriptors' typed setters, or into a list of values converted to their CLR types. Only scalar properties of
/// the EDM model may be given; navigations, nested resources and <c>@odata.bind</c> are refused (deep insert and deep
/// update are out of scope). As OData 4.01 §11.4.2 and §11.4.3 require, the value of a read-only property (one without a
/// setter) is ignored, as is, in an insert, that of a computed property (a concurrency token, a generated key, or a
/// property the database generates on insert and update or computes) and, in an update, that of a key or of any property
/// the database generates (a database default and a value generated on update included). Control annotations such as
/// <c>@odata.context</c> and <c>@odata.etag</c> are ignored too, so that the body of a read can be sent back as it is.
/// </summary>
internal static class ResourceReader
{
    private static readonly ODataPayloadValueConverter Converter = new();

    /// <summary>
    /// Reads a new entity from the request body.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="http">The request.</param>
    /// <param name="schema">The EDM model and its entity sets.</param>
    /// <param name="set">The descriptor of the set the entity is for.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <param name="maxBodySize">The largest body accepted, in bytes.</param>
    /// <returns>The new entity, made by the set's factory, with the body's values set.</returns>
    /// <exception cref="ODataRequestException">
    /// The body is not OData JSON, is larger than <paramref name="maxBodySize"/>, or is malformed or gives a value that
    /// is not allowed; the message names it.
    /// </exception>
    internal static async Task<T> ReadAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        HttpContext http,
        ODataSchema schema,
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet,
        long maxBodySize)
        where T : class
    {
        var values = await ReadValuesAsync(http, schema, set, edmSet, maxBodySize, update: false).ConfigureAwait(false);
        var item = (set.Create ?? throw set.CannotCreate())();
        foreach (var (property, value) in values)
        {
            property.Set(item, value);
        }

        return item;
    }

    /// <summary>
    /// Reads the properties the request body gives that the write takes, in body order, each checked and converted to
    /// the CLR type of its property. The values the service ignores are checked too, but left out.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="http">The request.</param>
    /// <param name="schema">The EDM model and its entity sets.</param>
    /// <param name="set">The descriptor of the set the body is for.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <param name="maxBodySize">The largest body accepted, in bytes.</param>
    /// <param name="update">
    /// Whether the body is an update's, whose key values are ignored, since the URL names the entity; an insert takes
    /// the value of a key the database does not generate.
    /// </param>
    /// <returns>Each property the write takes with its value.</returns>
    /// <exception cref="ODataRequestException">
    /// The body is not OData JSON, is larger than <paramref name="maxBodySize"/>, or is malformed or gives a value that
    /// is not allowed: a property the set does not expose, a navigation, <see langword="null"/> for a type that is not
    /// nullable, or a value that does not fit; the message names it.
    /// </exception>
    internal static async Task<IReadOnlyList<(ODataProperty<T> Property, object? Value)>> ReadValuesAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        HttpContext http,
        ODataSchema schema,
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet,
        long maxBodySize,
        bool update)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(edmSet);
        var resource = await ReadJsonAsync(http, schema, maxBodySize, reader => ReadResourceAsync(reader, edmSet, update)).ConfigureAwait(false);
        return Values(schema, set, edmSet.EntityType, resource, update);
    }

    /// <summary>
    /// Reads an OData JSON request body with a reader of the request's message: refuses a body that is not
    /// <c>application/json</c> (<c>415</c>) or is larger than <paramref name="maxBodySize"/> (<c>413</c>), lowers the
    /// server's own body limit to it where it can, and turns a refusal of the reader into a <c>400</c>, or a <c>415</c>
    /// for a content type it does not take. Values are kept as JSON gives them, for the caller to convert.
    /// </summary>
    /// <typeparam name="TResult">What the body is read into.</typeparam>
    /// <param name="http">The request.</param>
    /// <param name="schema">The EDM model.</param>
    /// <param name="maxBodySize">The largest body accepted, in bytes.</param>
    /// <param name="read">Reads the body with the message reader, which is disposed afterwards.</param>
    /// <returns>What <paramref name="read"/> gave.</returns>
    /// <exception cref="ODataRequestException">
    /// The body is not OData JSON, is larger than <paramref name="maxBodySize"/>, or is malformed.
    /// </exception>
    internal static async Task<TResult> ReadJsonAsync<TResult>(
        HttpContext http,
        ODataSchema schema,
        long maxBodySize,
        Func<ODataMessageReader, Task<TResult>> read)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(read);
        if (!IsJson(http.Request.ContentType))
        {
            throw ODataRequestException.UnsupportedMediaType("The body must be OData JSON (application/json).");
        }

        if (http.Request.ContentLength > maxBodySize)
        {
            throw ODataRequestException.PayloadTooLarge(maxBodySize);
        }

        // The server's own limit, where it can still be lowered, stops a body before it reaches the reader.
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature
            && (feature.MaxRequestBodySize is null || feature.MaxRequestBodySize > maxBodySize))
        {
            feature.MaxRequestBodySize = maxBodySize;
        }

        var settings = new ODataMessageReaderSettings
        {
            EnableMessageStreamDisposal = false,
            Version = ODataVersion.V4,
            MaxProtocolVersion = ODataVersion.V4,

            // Values are kept as JSON gives them and converted by the caller, so that a bad value is refused naming
            // its property or parameter.
            EnablePrimitiveTypeConversion = false,
        };
        var body = new BodyLimitStream(http.Request.Body, maxBodySize);
        var messageReader = new ODataMessageReader(new ODataHttpRequestMessage(http.Request, body), settings, schema.Model);
        try
        {
            return await read(messageReader).ConfigureAwait(false);
        }
        catch (ODataContentTypeException e)
        {
            throw ODataRequestException.UnsupportedMediaType(e.Message, e);
        }
        catch (ODataException e)
        {
            throw ODataRequestException.BadRequest(e.Message, e);
        }
        finally
        {
            messageReader.Dispose();
        }
    }

    private static bool IsJson(string? contentType)
        => MediaTypeHeaderValue.TryParse(contentType, out var mediaType)
            && mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);

    private static async Task<ODataResource> ReadResourceAsync(ODataMessageReader messageReader, IEdmEntitySetBase edmSet, bool update)
    {
        var unsupported = update ? "deep updates and @odata.bind are not supported" : "deep insert and @odata.bind are not supported";
        var reader = await messageReader.CreateODataResourceReaderAsync(edmSet, edmSet.EntityType).ConfigureAwait(false);
        ODataResource? resource = null;
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            switch (reader.State)
            {
                case ODataReaderState.NestedResourceInfoStart:
                    var name = ((ODataNestedResourceInfo)reader.Item).Name;
                    throw ODataRequestException.BadRequest(
                        $"The body gives '{name}', which is a navigation or nested resource; set the foreign key instead ({unsupported}).");
                case ODataReaderState.ResourceEnd:
                    resource = (ODataResource)reader.Item;
                    break;
                case ODataReaderState.ResourceStart or ODataReaderState.Completed:
                    break;
                default:
                    throw ODataRequestException.BadRequest($"The body holds something other than one resource ({reader.State}).");
            }
        }

        return resource ?? throw ODataRequestException.BadRequest("The body holds no resource.");
    }

    private static List<(ODataProperty<T> Property, object? Value)> Values<T>(
        ODataSchema schema,
        ODataEntitySet<T> set,
        IEdmEntityType edmType,
        ODataResource resource,
        bool update)
        where T : class
    {
        var values = new List<(ODataProperty<T> Property, object? Value)>();
        foreach (var property in resource.Properties.OfType<ODataProperty>())
        {
            var name = property.Name;
            if (schema.Property(set, name) is not ODataProperty<T> descriptor
                || edmType.FindProperty(name) is not IEdmStructuralProperty edmProperty)
            {
                throw ODataRequestException.BadRequest($"The property '{name}' is not a property of {set.Name}.");
            }

            // An ignored value is not read at all, so a null or a value of another shape does not refuse the body
            // (OData 4.01 §11.4.2, §11.4.3: the service MUST ignore it).
            if (!IsIgnored(schema, set, edmType, descriptor, update))
            {
                values.Add((descriptor, descriptor.ClrValue(Value(name, property.Value, edmProperty.Type))));
            }
        }

        return values;
    }

    /// <summary>
    /// Decides whether the service ignores a property's value in a body (OData 4.01 §11.4.2, §11.4.3): a read-only
    /// property; in an insert a computed one; in an update a key, which the URL gives, and every property the database
    /// generates, which the core refuses to change.
    /// </summary>
    private static bool IsIgnored<T>(ODataSchema schema, ODataEntitySet<T> set, IEdmEntityType edmType, ODataProperty<T> property, bool update)
        where T : class
        => !property.CanWrite
            || (update
                ? schema.IsIgnoredOnUpdate(set, property.Name) || edmType.Key().Any(k => string.Equals(k.Name, property.Name, StringComparison.Ordinal))
                : schema.IsComputed(set, property.Name));

    private static object? Value(string name, object? value, IEdmTypeReference type)
    {
        if (value is null or ODataNullValue)
        {
            return type.IsNullable
                ? null
                : throw ODataRequestException.BadRequest($"The property '{name}' cannot be null.");
        }

        if (!type.IsPrimitive())
        {
            return value;
        }

        // The conversion the reader would have made, with the property named when it fails.
        try
        {
            return Converter.ConvertFromPayloadValue(value, type);
        }
        catch (Exception e) when (e is ODataException or FormatException or InvalidCastException or OverflowException)
        {
            throw ODataRequestException.BadRequest(
                $"The value '{Excerpt.Of(value)}' is not valid for property '{name}' of type {type.FullName()}.",
                e);
        }
    }
}
