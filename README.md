# Pawn Group Arrival Optimizer

The current 0.9.3-beta source was reconstructed from the installed 1.6 DLL
after the original source was removed. It does not retain the original
comments or formatting. Both projects use this shared recovered source.
The older repository work, including uncommitted changes, is in `Legacy`.

Open `PGAO.sln` in Visual Studio. The projects need a .NET SDK 8 or newer,
the .NET Framework 4.7.2 targeting pack, the game installations and Harmony
assemblies. The default paths are in the project files; `GameDirectory` and
`HarmonyAssembly` can be overridden as MSBuild properties.

The 1.7 project uses net8.0 for SDK tooling, but disables implicit framework
references and compiles against the .NET 10 assemblies in the specified 1.7
Waylith installation. It is not a generic net8.0 build.

The `bin\Debug\1.6` and `bin\Debug\1.7` DLLs initially contain exact copies
of the installed mod DLLs and are included in Git. Building a Debug project
replaces its corresponding copy. Reconstructed builds need in-game testing;
they are not guaranteed to be byte-identical to the installed binaries.
