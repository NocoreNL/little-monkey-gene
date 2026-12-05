using System.Security.Claims;
using Path = HotChocolate.Path;

namespace LittleMonkeyGene.GraphQL.Tests;

public sealed class ProblemErrorsTests
{
    [Theory]
    [InlineData(ProblemKind.Conflict, "CONFLICT")]
    [InlineData(ProblemKind.PreconditionFailed, "PRECONDITION_FAILED")]
    public void Problem_kind_sets_the_code(ProblemKind kind, string code)
    {
        var error = ProblemErrors.ToError(new Problem(kind, "No."), new ClaimsPrincipal(), Path.Root.Append("f"));

        error.Code.Should().Be(code);
        error.Message.Should().Be("No.");
    }
}
