# CI/CD findings

Date: 2026-12-03. Design: `docs/superpowers/specs/2026-12-03-ci-cd-design.md`. Plan: `docs/superpowers/plans/2026-12-03-ci-cd.md`.

## DotNetDocs (task 1 spike)

- `DotNetDocs.Sdk` 2.0.1 builds the API reference on macOS with the .NET 11 SDK. It did not ask for `CloudNimble.EasyAF.Tools` or any access-restricted tool.
- It does not build the documented projects; it reads `bin/<Configuration>/<tfm>/<name>.dll` and its XML file. The solution must be built in the same configuration first.
- It finds documented projects by scanning the folder above the `.docsproj` for packable projects. `docs/api/` is two levels down, so the project sets `SolutionDir` to the repository root.
- Output, all generated: `api-reference/`, `conceptual/` (placeholder `.mdz` files) and `docs.json`, next to the `.docsproj`. It warns when `index.mdx` is missing.
- The extension method class in `Microsoft.Extensions.DependencyInjection` gets its own `Microsoft` namespace folder.
