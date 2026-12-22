namespace LittleMonkeyGene;

/// <summary>
/// The kind of write a request body is for, which decides the properties whose values the service takes and those it
/// ignores (OData 4.01 §11.4.2, §11.4.3).
/// </summary>
internal enum BodyWrite
{
    /// <summary>
    /// An insert (<c>POST</c>): every property an insert takes, a key the database does not generate included.
    /// </summary>
    Insert,

    /// <summary>
    /// An update (<c>PATCH</c>): every property an update takes. The key is ignored, since the URL names the entity;
    /// an alternate key is taken, and the core refuses to change it.
    /// </summary>
    Update,

    /// <summary>
    /// A replace (<c>PUT</c>): every property a replace sets. Keys, alternate keys included, are ignored and keep
    /// their database values.
    /// </summary>
    Replace,
}
