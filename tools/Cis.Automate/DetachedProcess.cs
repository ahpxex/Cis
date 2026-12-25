using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

// The system's own library, from its folder, never a file of its name beside the tool (paths, on other systems, stay as they are).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Cis.Automate;

/// <summary>
/// Starts a process on Windows apart from this one, as <c>nohup … &amp;</c> does on Unix: its output and errors go to
/// a log file, its input is empty, it has no console window, and it runs on when this process, its console or the
/// session that started it ends.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="System.Diagnostics.Process"/> can't do it: it hands a child either pipes this process reads (which keep
/// whoever runs this one waiting until the app exits) or this process's own handles (the same, for a caller reading
/// this one's output). So the process is made with <c>CreateProcessW</c>, inheriting only the log and <c>NUL</c>, named
/// in its handle list: no other handle of this process (a pipe its caller waits on) leaks into it.
/// </para>
/// <para>
/// It gets a console of its own that isn't shown (<c>CREATE_NO_WINDOW</c>; programs it starts, as <c>dotnet watch</c>
/// starts the app, share it rather than open windows), its own process group (Ctrl+C typed where this one runs doesn't
/// reach it) and, where the job this process is in allows, leaves that job: an SSH session's job ends everything in it
/// when the session closes.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal static unsafe partial class DetachedProcess
{
    /// <summary>Starts <paramref name="command"/> (found as <c>CreateProcessW</c> finds a program: on the PATH, <c>.exe</c> added) and returns its process id.</summary>
    /// <param name="environment">Variables set for it over this process's own.</param>
    /// <exception cref="Win32Exception">It couldn't be started.</exception>
    public static int Start(IReadOnlyList<string> command, string log, string workingDirectory, IReadOnlyDictionary<string, string> environment)
    {
        using var output = File.Open(log, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        using var input = File.OpenHandle("NUL", FileMode.Open, FileAccess.Read);
        Inheritable(output.SafeFileHandle);
        Inheritable(input);

        var line = CommandLine(command);
        var block = EnvironmentBlock(environment);
        var handles = stackalloc nint[2] { output.SafeFileHandle.DangerousGetHandle(), input.DangerousGetHandle() };
        nuint size = 0;
        _ = InitializeProcThreadAttributeList(null, 1, 0, &size);
        var attributes = (void*)NativeMemory.Alloc(size);
        try
        {
            if (InitializeProcThreadAttributeList(attributes, 1, 0, &size) == 0) throw new Win32Exception();
            try
            {
                if (UpdateProcThreadAttribute(attributes, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, (nuint)(2 * sizeof(nint)), null, null) == 0)
                    throw new Win32Exception();
                var startup = new STARTUPINFOEXW
                {
                    StartupInfo = new STARTUPINFOW
                    {
                        cb = (uint)sizeof(STARTUPINFOEXW),
                        dwFlags = STARTF_USESTDHANDLES,
                        hStdInput = handles[1],
                        hStdOutput = handles[0],
                        hStdError = handles[0],
                    },
                    lpAttributeList = attributes,
                };
                const uint Flags = CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP | CREATE_UNICODE_ENVIRONMENT | EXTENDED_STARTUPINFO_PRESENT;
                // Out of this process's job where it may leave; where it may not (the job forbids it), in it.
                if (TryCreate(line, block, workingDirectory, Flags | CREATE_BREAKAWAY_FROM_JOB, &startup, out var pid, out var error)) return pid;
                if (error == ERROR_ACCESS_DENIED && TryCreate(line, block, workingDirectory, Flags, &startup, out pid, out error)) return pid;
                throw new Win32Exception(error);
            }
            finally
            {
                DeleteProcThreadAttributeList(attributes);
            }
        }
        finally
        {
            NativeMemory.Free(attributes);
        }
    }

    private static bool TryCreate(string line, string block, string directory, uint flags, STARTUPINFOEXW* startup, out int pid, out int error)
    {
        // CreateProcessW may write into the command line, so it gets a copy of its own.
        var text = line.ToCharArray();
        Array.Resize(ref text, text.Length + 1);
        PROCESS_INFORMATION info;
        int created;
        fixed (char* commandLine = text)
        fixed (char* environment = block)
        fixed (char* folder = directory)
        {
            created = CreateProcessW(null, commandLine, null, null, 1, flags, environment, folder, startup, &info);
        }
        if (created == 0)
        {
            (pid, error) = (0, Marshal.GetLastPInvokeError());
            return false;
        }
        _ = CloseHandle(info.hThread);
        _ = CloseHandle(info.hProcess);
        (pid, error) = ((int)info.dwProcessId, 0);
        return true;
    }

    private static void Inheritable(SafeFileHandle handle)
    {
        if (SetHandleInformation(handle.DangerousGetHandle(), HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT) == 0) throw new Win32Exception();
    }

    /// <summary>
    /// The command line that a program's C runtime (<c>CommandLineToArgvW</c>'s rules) splits back into
    /// <paramref name="command"/>: a word with a space, a tab or a quote (or none at all) quoted, its quotes and the
    /// backslashes before them escaped.
    /// </summary>
    internal static string CommandLine(IReadOnlyList<string> command)
    {
        var line = new StringBuilder();
        foreach (var word in command)
        {
            if (line.Length > 0) line.Append(' ');
            if (word.Length > 0 && word.AsSpan().IndexOfAny(" \t\"") < 0)
            {
                line.Append(word);
                continue;
            }
            line.Append('"');
            var backslashes = 0;
            foreach (var c in word)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                // Backslashes before a quote are escaped, and so is the quote; before anything else they are themselves.
                line.Append('\\', c == '"' ? (backslashes * 2) + 1 : backslashes);
                line.Append(c);
                backslashes = 0;
            }
            // Before the closing quote, they are escaped so as not to escape it.
            line.Append('\\', backslashes * 2);
            line.Append('"');
        }
        return line.ToString();
    }

    /// <summary>This process's environment with <paramref name="overrides"/> set, as <c>CreateProcessW</c> takes it: sorted, each <c>NAME=value</c> ended by a zero, and a zero after the last.</summary>
    private static string EnvironmentBlock(IReadOnlyDictionary<string, string> overrides)
    {
        var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            variables[(string)entry.Key] = (string?)entry.Value ?? "";
        foreach (var (name, value) in overrides) variables[name] = value;
        var block = new StringBuilder();
        foreach (var (name, value) in variables) block.Append(name).Append('=').Append(value).Append('\0');
        return block.Append('\0').ToString();
    }

    private const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    private const uint CREATE_NEW_PROCESS_GROUP = 0x00000200;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const uint STARTF_USESTDHANDLES = 0x00000100;
    private const uint HANDLE_FLAG_INHERIT = 0x1;
    private const nuint PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x20002;
    private const int ERROR_ACCESS_DENIED = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOW
    {
        public uint cb;
        public char* lpReserved;
        public char* lpDesktop;
        public char* lpTitle;
        public uint dwX;
        public uint dwY;
        public uint dwXSize;
        public uint dwYSize;
        public uint dwXCountChars;
        public uint dwYCountChars;
        public uint dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public byte* lpReserved2;
        public nint hStdInput;
        public nint hStdOutput;
        public nint hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEXW
    {
        public STARTUPINFOW StartupInfo;
        public void* lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public nint hProcess;
        public nint hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int CreateProcessW(char* applicationName, char* commandLine, void* processAttributes, void* threadAttributes,
        int inheritHandles, uint creationFlags, void* environment, char* currentDirectory, STARTUPINFOEXW* startupInfo, PROCESS_INFORMATION* processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int InitializeProcThreadAttributeList(void* attributeList, int attributeCount, uint flags, nuint* size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int UpdateProcThreadAttribute(void* attributeList, uint flags, nuint attribute, void* value, nuint size, void* previousValue, nuint* returnSize);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(void* attributeList);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetHandleInformation(nint handle, uint mask, uint flags);

    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint handle);
}
