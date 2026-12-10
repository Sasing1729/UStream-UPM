# UStream

Observe Unity Entities components and dynamic buffers through R3 and synchronize observable collections with ECS data.

## Install

Requires Unity 6.6.12f1 or later.

**Already have R3 and ObservableCollections.R3?** Install UStream directly from the Git URL below. UStream uses the assemblies already in your project.

**Missing either dependency?**

1. If NuGetForUnity is missing, open **Window > Package Management > Package Manager**, choose **+ > Install package from git URL**, and enter:

   ```text
   https://github.com/GlitchEnzo/NuGetForUnity.git?path=/src/NuGetForUnity
   ```

2. Open **NuGet > Manage NuGet Packages**. Install whichever packages are missing. The verified versions are **R3 1.3.1** and **ObservableCollections.R3 3.3.4**. NuGetForUnity resolves their transitive dependencies.

### Add UStream from Git

In **Package Manager > + > Install package from git URL**, paste the URL copied from this repository's **Code > HTTPS** menu:

```text
https://github.com/Sasing1729/UStream-UPM.git
```

Unity Package Manager installs the required Unity packages automatically. The UStream package ID is `com.sasing1729.ustream`. To pin version 0.1.1, append `#v0.1.1` to the URL.

## Get started

Follow the [User Guide](Documentation/UserGuide.md) for a runnable example. In Play mode, open **Window > UStream > CDC Monitor** to inspect change tracking.

See [Third-Party Notices](<Third-Party Notices.txt>) for dependency licenses.
