# Windows Network Simulator bundle

The Windows build of Gamma copies the simulator into its `NetworkSimulator` output folder. The bundle is built from CertExam Studio Alpha `2.6.9.0` at commit `2d3fa1647ad4c5cf8f65bdaed9e71fcb26cdfffb`.

To refresh the bundle, apply `alpha-gamma-bridge.patch` in a clean checkout of that Alpha revision and build `CertExamStudio V2.0.csproj` in Release. Copy the main DLL, its dependency manifest, managed dependency DLLs, Windows runtime assets (preserving the `runtimes` directory structure), and third-party notices from that build.
