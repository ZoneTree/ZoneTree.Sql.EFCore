# Validation and releases

The [provider workflow](../.github/workflows/provider.yml) runs a separate Release build for EF Core 10 and 11. Pull requests and pushes use source revisions of the drivers pinned in that file. The job runs the functional suite and all four combinations of transport and query mode for the upstream suites, publishes and runs the AOT smoke application, packs the providers, and tests an application with only NuGet references. Each matrix job uploads its two provider packages.

## Local validation

Use the .NET 11 SDK and install the .NET 10 runtime. Comparing the specification results uses Python 3.10 or later. The Native AOT test also needs a native compiler and zlib development files on Linux. Run the following in a fresh checkout for each major, changing `EFCoreMajor` to `10` for the older version. The example uses released drivers. For unpublished drivers use adjacent checkouts, omit `UsePackages` and pack matching versions of the SQL engine, client and server into a separate local feed. Include that feed in the consumer restore.

```sh
export EFCoreMajor=11
export UsePackages=true
dotnet build -c Release
dotnet test tests/ZoneTree.Sql.EFCore.Tests -c Release --no-build
results=".tmp/codex/validation/specifications-$EFCoreMajor"
for server in 0 1; do
  for native in 1 0; do
    ZONETREE_SPEC_SERVER=$server ZONETREE_SPEC_NATIVE=$native \
      dotnet test tests/ZoneTree.Sql.EFCore.Specifications -c Release --no-build \
      --results-directory "$results" --logger "trx;LogFileName=$server-$native.trx"
  done
done
python3 .github/compare-specifications.py "$results"/*.trx
dotnet publish tests/ZoneTree.Sql.EFCore.AotSmoke -c Release -r linux-x64 -o .tmp/codex/validation/native
.tmp/codex/validation/native/ZoneTree.Sql.EFCore.AotSmoke
dotnet pack src/ZoneTree.Sql.EFCore -c Release -o .tmp/codex/validation/packages
dotnet pack src/ZoneTree.Sql.EFCore.Server -c Release -o .tmp/codex/validation/packages
dotnet restore tests/ZoneTree.Sql.EFCore.PackageSmoke --source .tmp/codex/validation/packages --source https://api.nuget.org/v3/index.json
dotnet run --project tests/ZoneTree.Sql.EFCore.PackageSmoke -c Release --no-restore
```

A successful AOT run prints `AOT smoke passed for embedded and server`. CI checks the generated parameter factory, direct terminal reader and captured parameter interceptor before executing the application. Native AOT support is experimental. The package consumer checks inserts, updates and a parameterized LINQ query on both transports.

## Updating EF Core

Run the [compliance tests](../tests/ZoneTree.Sql.EFCore.Specifications/ComplianceTests.cs) for each major when updating the EF packages.

```sh
for major in 10 11; do
  dotnet test tests/ZoneTree.Sql.EFCore.Specifications -c Release -p:EFCoreMajor=$major \
    --filter FullyQualifiedName~Specifications.Compliance
done
```

EF's `RelationalComplianceTestBase` checks for public concrete test classes deriving from the upstream bases and for query fixtures with SQL logging support. The inventory lists bases without a derived suite, including abstract parents, unsupported features and cases covered separately by provider tests. A base class count alone cannot measure feature coverage.

- [Common entries](../tests/ZoneTree.Sql.EFCore.Specifications/Uncovered.common.txt) apply to both majors.
- [EF Core 10 entries](../tests/ZoneTree.Sql.EFCore.Specifications/Uncovered.10.txt) and [EF Core 11 entries](../tests/ZoneTree.Sql.EFCore.Specifications/Uncovered.11.txt) account for version-specific suites and namespace changes.

Investigate each newly reported base. Add the provider fixture where applicable, or record the exact upstream type name in the appropriate list and explain the gap in the change. Remove entries as suites are implemented. If only one major gains coverage, move its common entry to the other major's list. The check rejects duplicates, unknown types and entries with an implementation.

## Publishing

1. Set the version in `Directory.Build.props` and verify the corresponding driver versions are available on nuget.org.
2. Configure the GitHub `nuget` environment, the `NUGET_USER` variable and NuGet trusted publishing for `provider.yml`. Configure environment reviewers if your release process requires them.
3. Run **Build, test and package** manually from `main` with **publish** selected. This switches verification to published drivers. After both matrix jobs pass, the release job downloads the four tested packages and requests a short-lived NuGet publishing key.
4. Verify all four packages on the feed. A failed push stops the job. Inspect the uploaded artifacts and package versions before retrying a partially completed release.

Ordinary pushes, pull requests and manual runs with publishing unchecked only upload workflow artifacts.
