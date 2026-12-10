# Dependencies

1. Install [NuGetForUnity](https://github.com/GlitchEnzo/NuGetForUnity) in Unity Package Manager from `https://github.com/GlitchEnzo/NuGetForUnity.git?path=/src/NuGetForUnity`.
2. Open **NuGet > Manage NuGet Packages**. Install **R3** 1.3.1 and **ObservableCollections.R3** 3.3.4. NuGetForUnity resolves **ObservableCollections** 3.3.4 and the transitive NuGet dependencies. Reuse compatible copies already in the project.
3. Install UStream from the URL in the [README](../README.md). Unity Package Manager resolves Entities, Collections, Burst, and Mathematics.
