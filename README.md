# Cis

A native GUI framework written in pure C# for .NET 10.

Cis draws its own UI on the GPU (Metal on macOS) instead of wrapping platform widgets, and does so without
native third-party libraries such as Skia, HarfBuzz or FreeType: layout, path rasterization, OpenType parsing,
shaping and text layout are implemented in C#, and only operating-system APIs are called through P/Invoke.
Applications describe their UI declaratively in C#, with control functions and named arguments, on top of a
retained element tree driven by fine-grained reactive signals.

> **Status: preview.** The first platform is macOS (developed and tested on macOS 26 on Apple silicon). On
> other operating systems `DesktopApp.Run` throws `PlatformNotSupportedException`. APIs will change between
> previews.

## Getting started

```sh
dotnet new console -n Hello
cd Hello
dotnet add package Cis --prerelease
```

Replace `Program.cs` with:

```csharp
using Cis;
using Cis.Desktop;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

DesktopApp.Run(new Application(() => Window("Hello", size: new Size(420, 240), content: Counter)));

// A component: a method that runs once. Its locals are its state; what reads them updates when they change.
static void Counter()
{
    var clicks = new Signal<int>(0);
    StackPanel(spacing: 12, padding: 24, content: () =>
    {
        Label("Hello from Cis", fontSize: 22, fontWeight: 700);
        Label(() => $"Clicked {clicks.Value} times");
        Button("Click me", onClick: () => clicks.Value++);
    });
}
```

and run it with `dotnet run`. The second label reads the signal, so it updates by itself when the button changes
it; nothing else is rebuilt.

Controls are functions (`Label`, `Button`, `TextBox`, `StackPanel`, `Grid`, ...) that take named arguments and add
their element to the `content` block they are called in. Every one takes the same common parameters after its own:
size, margin and padding, alignment, foreground, background and border, opacity, theme, visibility, enabled state,
accessibility, focus and pointer callbacks (`onPointerDown`, `onLostFocus`, ...), and its `row` and `column` in a
`Grid`. A value that changes is passed as a signal or `Bind(() => ...)`; parts that come and go are `Show`, `Switch`
and `For`. Drawing your own is `Paint(draw: (context, size) =>
...)`, animating it is `Clock`, and `UseTheme()` gives a component the theme it is built in.

Apps can be published with NativeAOT (`<PublishAot>true</PublishAot>`, then
`dotnet publish -c Release -r osx-arm64`): the libraries use no reflection and are trimming- and AOT-safe.

Two samples show it in use:

- The [Gallery](https://github.com/ahpxex/Cis/tree/master/samples/Cis.Gallery) shows every control, a page each
  behind a sidebar: text in many scripts, buttons and check boxes, text boxes (two-way binding, password,
  multi-line), panels and grids, custom drawing, and a virtualized list of ten thousand items, in light and dark
  themes.
- [Todos](https://github.com/ahpxex/Cis/tree/master/samples/Cis.Todo) is a reminders app after Apple's: smart lists
  (Today, Scheduled, All, Flagged, Completed) with their counts, lists of your own in colors, reminders with notes,
  due days, flags and priorities typed and set in place, search, keyboard control, and data kept in a file. It
  follows the system into dark mode, and its sidebar runs up under the window's buttons. Its tests drive it as a user
  would, through what assistive technology reads.

## What's in the package

The `Cis` package contains these assemblies:

| Assembly | Contents |
| --- | --- |
| `Cis.Core` | Geometry, color, reactive state (`Signal`, `Computed`, `Effect`, `Owner`) and the UI-thread `Dispatcher`. |
| `Cis.Graphics` | Scene display list and `DrawingContext`, paths and stroking, an anti-aliasing coverage rasterizer, mask atlas, color glyphs, image decoding (PNG, JPEG, GIF, WebP, BMP, ICO, animations included) and SVG, PNG and JPEG encoding. |
| `Cis.Text` | OpenType parsing (TrueType and CFF outlines, variations, COLR and sbix), shaping ported from HarfBuzz for every script, font matching and fallback, Unicode segmentation, line breaking and bidi, paragraph layout. |
| `Cis.Platform` | The platform abstraction: windows, pointer and keyboard input, text input (IME), accessibility, clipboard, system fonts. |
| `Cis.UI` | `Application` and `Window`, the element tree, layout, input routing, focus, theming, accessibility, the control functions (`Cis.UI.Markup`), and controls: `Label`, `Button`, `CheckBox`, `TextBox`, `ScrollView`, `VirtualList`, `StackPanel`, `Grid`, `Box`, `Paint`, `Clock`. |
| `Cis.Desktop` | `DesktopApp.Run`, which runs an app on the backend of the operating system it starts on. |
| `Cis.Platform.MacOS` | The AppKit backend: windows with a render thread each, input, IME, VoiceOver, clipboard. |
| `Cis.Rendering.Metal` | The Metal renderer. |
| `Cis.Rendering.Software` | The CPU renderer: the fallback where Metal isn't available, and the reference for tests. |
| `Cis.Platform.Headless` | A windowless backend that renders in memory, for tests and tools. |
| `Cis.Interop.ObjC` | Objective-C interop for the Apple backends (internal). |

## Roadmap

Cis aims to run one codebase on every major platform, delivered in three phases:

1. **macOS**: in preview now.
2. **Linux and Windows** backends.
3. **Mobile**: iOS and Android.

See [docs/ROADMAP.md](https://github.com/ahpxex/Cis/blob/master/docs/ROADMAP.md) (in Chinese).

## Building

```sh
dotnet build Cis.slnx
dotnet test Cis.slnx
```

Requires the .NET 10 SDK.

## License

Cis is under the [MIT license](https://github.com/ahpxex/Cis/blob/master/LICENSE).

`Cis.Text` ports HarfBuzz's shaping code and contains data derived from the Unicode Character Database and from
Microsoft's Universal Shaping Engine data. Their licenses (HarfBuzz's Old MIT license, the Unicode License v3 and
Microsoft's MIT license) are in the package's `licenses/` folder and next to the code in
[src/Cis.Text](https://github.com/ahpxex/Cis/tree/master/src/Cis.Text).
