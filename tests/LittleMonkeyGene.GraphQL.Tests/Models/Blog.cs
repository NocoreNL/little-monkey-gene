using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.GraphQL.Tests.Models;

public class Article
{
    public int Id { get; set; }

    public string Title { get; set; } = string.Empty;

    public bool Draft { get; set; }

    public List<Topic> Topics { get; set; } = [];
}

public class Topic
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool Hidden { get; set; }

    public List<Article> Articles { get; set; } = [];
}

/// <summary>
/// Articles and topics in a many-to-many relationship: <see cref="Article.Topics"/> and <see cref="Topic.Articles"/>
/// are skip navigations over a join entity EF Core makes by convention, which has no CLR type of its own.
/// </summary>
public class BlogContext(DbContextOptions<BlogContext> options) : DbContext(options)
{
    public DbSet<Article> Articles => Set<Article>();

    public DbSet<Topic> Topics => Set<Topic>();
}
