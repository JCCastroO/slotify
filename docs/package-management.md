# Package management

Slotify uses [NuGet Central Package Management](https://learn.microsoft.com/nuget/consume-packages/central-package-management). Every package version lives in one file, `Directory.Packages.props`, at the repository root.

Shared project properties (`TargetFramework`, `Nullable`, `ImplicitUsings`) live in `Directory.Build.props`. Keep only project-specific properties (`OutputType`, `IsPackable`, `UserSecretsId`, ...) in each `.csproj`.

## Adding a package

1. Add the version to `Directory.Packages.props`, keeping the list alphabetical:

   ```xml
   <PackageVersion Include="Some.Package" Version="1.2.3" />
   ```

2. Reference the package in the project that needs it, without a version:

   ```xml
   <PackageReference Include="Some.Package" />
   ```

A `Version` attribute on a `PackageReference` fails restore (NU1008). To upgrade a package, change its version in `Directory.Packages.props` only.
