namespace Cis.Graphics;

/// <summary>Draws scenes onto one render target (a window surface or an offscreen image).</summary>
public interface IRenderer : IDisposable
{
    /// <summary>
    /// Renders <paramref name="scene"/>. <paramref name="size"/> is the target size in logical units and
    /// <paramref name="scale"/> the number of device pixels per logical unit.
    /// </summary>
    /// <returns>False if the frame was skipped (e.g. no drawable was available); the caller should retry next frame.</returns>
    bool Render(Scene scene, Size size, float scale);
}
