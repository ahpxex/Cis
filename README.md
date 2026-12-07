# Cis

A native GUI framework written in pure C# for .NET 10.

Cis draws its own UI on the GPU (Metal on macOS) instead of wrapping platform widgets, and does so without
native third-party libraries such as Skia, HarfBuzz or FreeType: layout, path rasterization and text are
implemented in C#, and only operating-system APIs are called through P/Invoke. Applications describe their
UI declaratively in C# on top of a retained element tree driven by fine-grained reactive signals.

> **Status: early development.** The NuGet package is a preview of the foundation libraries. There is
> no windowing or UI layer yet, and APIs will change.

## Package

```sh
dotnet add package Cis --prerelease
```

The `Cis` package contains these assemblies:

| Assembly | Contents |
| --- | --- |
| `Cis.Core` | Geometry, color, reactive state (`Signal`, `Computed`, `Effect`, `Owner`) and the UI-thread `Dispatcher`. |
| `Cis.Graphics` | Scene display list and `DrawingContext`, vector paths and stroking, a pure C# anti-aliasing rasterizer and mask atlas. |

## Roadmap

Cis aims to run one codebase on every major platform, delivered in three phases:

1. **macOS**
   - Metal renderer (instanced SDF primitives, glyph/path mask atlas)
   - Pure C# OpenType parsing, shaping and text layout
   - macOS (AppKit) platform backend, including IME text input
   - UI layer: layout, input routing, focus, theming and controls
2. **Linux and Windows** backends
3. **Mobile**: iOS and Android

## Building

```sh
dotnet build Cis.slnx
dotnet test Cis.slnx
```

Requires the .NET 10 SDK.

## License

[MIT](LICENSE)
