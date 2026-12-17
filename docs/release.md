# Publishing the providers

The embedded and server packages share a version for each EF Core major. [Directory.Build.props](../Directory.Build.props) sets the provider version. [Directory.Packages.props](../Directory.Packages.props) defines the EF Core dependency ranges.

| EF Core | Embedded package | Server package |
| --- | --- | --- |
| 10 | `ZoneTree.Sql.EFCore` 10.x | `ZoneTree.Sql.EFCore.Server` 10.x |
| 11 | `ZoneTree.Sql.EFCore` 11.x | `ZoneTree.Sql.EFCore.Server` 11.x |

## Dependencies

Local restores use stable ZoneTree.Sql packages by default. The [build workflow](../.github/workflows/dotnet.yml) selects the newest stable version available for all three packages on NuGet. It uses that release for the engine, client and server across every job. The generated packages record the resolved driver version as their minimum dependency.

## Verify and publish

1. Set the release version and check the package descriptions, README and license.
2. Run **Build and Test** on the release commit. Select **Run the full specification matrix and Native AOT smoke tests** for the extended checks. See [local validation](../.github/CONTRIBUTING.md#testing).
3. Configure the GitHub `nuget` environment, the `NUGET_USER` variable and NuGet trusted publishing for `publish-nuget.yml`.
4. Run [Publish NuGet Packages](../.github/workflows/publish-nuget.yml) manually from `main`. The same full-test option is available here. The workflow builds and tests the packages, checks both tags and all four NuGet versions, then publishes the tested artifacts and symbols. It creates a GitHub release for each EF Core major.
5. Verify the four versions on NuGet. If a push failed partway through, inspect the published versions and the run's artifacts before uploading any missing packages.

Pushes, pull requests and manual **Build and Test** runs never publish packages.
