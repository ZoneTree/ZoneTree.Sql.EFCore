# Contributing to ZoneTree.Sql.EFCore

Use [issues](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/issues) to report bugs or discuss changes to the public API, dependencies or SQL behavior. Follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Building

Use the .NET 11 SDK and C# 15. Install the .NET 10 runtime to test the EF Core 10 line. Commands run from the repository root.

```bash
dotnet build -c Release
dotnet build -c Release -p:EFCoreMajor=10
```

The default build targets EF Core 11. [Central package management](../Directory.Packages.props) keeps the EF components on the same line. A normal restore uses stable NuGet drivers. To reproduce a driver-specific issue, pass `-p:ZoneTreeSqlVersion=VERSION`. To develop against local sources, set `ZoneTreeSqlRoot` to the parent directory containing both `ZoneTree.Sql` and `ZoneTree.Sql.Server`.

## Testing

`dotnet test` runs the provider tests and a short selection of EF specifications. The provider tests start their own loopback server and exercise native and ADO.NET execution.

```bash
dotnet test -c Release
dotnet test -c Release -p:EFCoreMajor=10
```

An explicit filter replaces the short selection. For example, run the store-generated value tests with the server and native queries enabled.

```bash
ZONETREE_SPEC_SERVER=1 ZONETREE_SPEC_NATIVE=1 \
  dotnet test tests/ZoneTree.Sql.EFCore.Specifications -c Release --filter FullyQualifiedName~Integrity.StoreGenerated
```

### Full validation

Run `dotnet test -c Release -p:FullTests=true` for all specifications on one configuration. The defaults are embedded storage and native queries. Set `ZONETREE_SPEC_SERVER=1` for TCP or `ZONETREE_SPEC_NATIVE=0` for ADO.NET.

To compare all four configurations, use Bash and Python 3.10 or later. This script runs configurations sequentially and defaults to four logical processors. Set `DOTNET_PROCESSOR_COUNT` to change that limit.

```bash
bash scripts/test-all.sh 11
```

Omit the major version to run both lines. The script compares names and results across configurations. On GitHub, the full matrix and Native AOT smoke tests are opt-in under **Run workflow**.

## Pull requests

- Include a focused regression test. Query changes should preserve EF semantics for nulls, tracking, conversions and ordering. Exercise both transports when a change touches connections or commands.
- For changes to query or write performance, describe the workload and include [benchmark results](../docs/perf.md) with matching checksums.
- When updating EF, run the compliance tests. The [common inventory](../tests/ZoneTree.Sql.EFCore.Specifications/Uncovered.common.txt) and the [10](../tests/ZoneTree.Sql.EFCore.Specifications/Uncovered.10.txt) and [11](../tests/ZoneTree.Sql.EFCore.Specifications/Uncovered.11.txt) inventories list upstream test bases without a derived suite. Remove entries as suites are implemented and explain any additions.
- Follow the existing C# formatting. Use underscores to group thousands in Markdown tables and a dot for decimals. Keep commands and code executable.
- Keep dependencies small and preserve third-party notices. Contributions are distributed under the [MIT license](../LICENSE).

See [publishing the providers](../docs/release.md) for package validation and releases.
