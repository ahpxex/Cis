using System.Runtime.CompilerServices;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>
/// Points the renderer's shader cache at a folder in the temporary folder before any test makes a device, so the tests
/// never write the user's local application data, and what the user's folder holds doesn't change what they measure.
/// </summary>
internal static class TestShaderFolder
{
    [ModuleInitializer]
    internal static void Use() =>
        D3D11Device.CompiledShaders.Cache = new ShaderCache(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cis-tests", "shaders"));
}
