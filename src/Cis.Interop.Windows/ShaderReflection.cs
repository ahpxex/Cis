using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// What the compiler reports of a compiled shader (ID3D11ShaderReflection): its constant and structured buffers, the
/// layout of their structs and where its resources are bound. Tests read it to check that the C# mirrors of the
/// shader's structs match the layout the compiler chose.
/// </summary>
/// <remarks>
/// The buffer, variable and type objects it gives are not COM objects (they have no IUnknown slots) and belong to the
/// reflection: they are never released and are valid while it is held.
/// </remarks>
internal unsafe struct ID3D11ShaderReflection
{
    /// <summary>
    /// The constant buffer named <paramref name="name"/>, or for a structured buffer the buffer of its element, named
    /// after the resource. Never null: an unknown name gives an object whose methods fail.
    /// </summary>
    public ID3D11ShaderReflectionConstantBuffer* GetConstantBufferByName(string name)
    {
        var bytes = D3DCompiler.NullTerminated(name);
        fixed (byte* named = bytes)
        {
            return ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11ShaderReflection*, byte*, ID3D11ShaderReflectionConstantBuffer*>)Com.Slot(ref this, 5))(
                Com.This(ref this), named);
        }
    }

    /// <summary>Where the resource named <paramref name="name"/> is bound; fails when the shader has none by that name.</summary>
    public int GetResourceBindingDescByName(string name, D3D11ShaderInputBindDesc* desc)
    {
        var bytes = D3DCompiler.NullTerminated(name);
        fixed (byte* named = bytes)
        {
            return ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11ShaderReflection*, byte*, D3D11ShaderInputBindDesc*, int>)Com.Slot(ref this, 11))(
                Com.This(ref this), named, desc);
        }
    }
}

/// <summary>A constant buffer, or a structured buffer's element, of a reflected shader (ID3D11ShaderReflectionConstantBuffer).</summary>
internal unsafe struct ID3D11ShaderReflectionConstantBuffer
{
    public int GetDesc(D3D11ShaderBufferDesc* desc) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11ShaderReflectionConstantBuffer*, D3D11ShaderBufferDesc*, int>)Com.Slot(ref this, 0))(
            Com.This(ref this), desc);

    public ID3D11ShaderReflectionVariable* GetVariableByIndex(uint index) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11ShaderReflectionConstantBuffer*, uint, ID3D11ShaderReflectionVariable*>)Com.Slot(ref this, 1))(
            Com.This(ref this), index);
}

/// <summary>A variable of a reflected buffer (ID3D11ShaderReflectionVariable).</summary>
internal unsafe struct ID3D11ShaderReflectionVariable
{
    public int GetDesc(D3D11ShaderVariableDesc* desc) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11ShaderReflectionVariable*, D3D11ShaderVariableDesc*, int>)Com.Slot(ref this, 0))(
            Com.This(ref this), desc);

    /// <summary>The variable's type (GetType, renamed as it would hide <see cref="object.GetType"/>).</summary>
    public ID3D11ShaderReflectionType* GetVariableType() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11ShaderReflectionVariable*, ID3D11ShaderReflectionType*>)Com.Slot(ref this, 1))(Com.This(ref this));
}

/// <summary>The type of a reflected variable, or of a struct's member (ID3D11ShaderReflectionType).</summary>
internal unsafe struct ID3D11ShaderReflectionType
{
    public int GetDesc(D3D11ShaderTypeDesc* desc) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11ShaderReflectionType*, D3D11ShaderTypeDesc*, int>)Com.Slot(ref this, 0))(
            Com.This(ref this), desc);

    public ID3D11ShaderReflectionType* GetMemberTypeByIndex(uint index) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11ShaderReflectionType*, uint, ID3D11ShaderReflectionType*>)Com.Slot(ref this, 1))(
            Com.This(ref this), index);

    /// <summary>The name of member <paramref name="index"/>, as the struct declares it.</summary>
    public string? GetMemberTypeName(uint index) => Marshal.PtrToStringUTF8((nint)
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11ShaderReflectionType*, uint, byte*>)Com.Slot(ref this, 3))(Com.This(ref this), index));
}

/// <summary>D3D11_SHADER_BUFFER_DESC.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11ShaderBufferDesc
{
    public byte* Name;
    public uint Type;
    public uint Variables;
    public uint Size;
    public uint Flags;
}

/// <summary>D3D11_SHADER_VARIABLE_DESC.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11ShaderVariableDesc
{
    public byte* Name;
    public uint StartOffset;
    public uint Size;
    public uint Flags;
    public void* DefaultValue;
    public uint StartTexture;
    public uint TextureSize;
    public uint StartSampler;
    public uint SamplerSize;
}

/// <summary>D3D11_SHADER_TYPE_DESC: <see cref="Offset"/> is a member's from the start of its struct.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11ShaderTypeDesc
{
    public uint Class;
    public uint Type;
    public uint Rows;
    public uint Columns;
    public uint Elements;
    public uint Members;
    public uint Offset;
    public byte* Name;
}

/// <summary>D3D11_SHADER_INPUT_BIND_DESC: <see cref="BindPoint"/> is the register (<c>t0</c>, <c>b0</c>) a resource is bound to.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11ShaderInputBindDesc
{
    public byte* Name;
    public D3DShaderInputType Type;
    public uint BindPoint;
    public uint BindCount;
    public uint Flags;
    public uint ReturnType;
    public uint Dimension;
    public uint NumSamples;
}

/// <summary>D3D_SHADER_INPUT_TYPE: what kind of resource a shader binds.</summary>
internal enum D3DShaderInputType : uint
{
    ConstantBuffer = 0,
    TextureBuffer = 1,
    Texture = 2,
    Sampler = 3,
    ReadWriteTyped = 4,
    Structured = 5,
}
