using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Limits a caller context class, a hook class or an operation class to the database contexts it names. A class
/// without it applies to every context of its project that it can apply to; a class may implement it for several
/// contexts, and a base class or an interface that implements it limits the classes that derive from it or implement
/// it. Only contexts declared in the same project, with <see cref="ApiContextAttribute"/> or
/// <see cref="ApiContextAttribute{TContext}"/>, may be named (LMG041); a class in a hook library may name any context,
/// and a project that does not declare it does not use it.
/// </summary>
/// <typeparam name="TContext">A database context the class applies to.</typeparam>
public interface IForContext<TContext>
    where TContext : DbContext;
