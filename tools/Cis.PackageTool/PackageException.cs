namespace Cis.PackageTool;

/// <summary>A package that can't be made, with why in words for whoever builds the app.</summary>
internal sealed class PackageException(string message, Exception? inner = null) : Exception(message, inner);
