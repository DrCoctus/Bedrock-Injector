using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace BedrockInjector;

public static class DllInjector
{
    private const uint PROCESS_CREATE_THREAD = 0x0002;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_VM_READ = 0x0010;

    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint VirtualAllocEx(nint hProcess, nint lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(nint hProcess, nint lpAddress, nuint dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(nint hProcess, nint lpBaseAddress, byte[] lpBuffer, nuint nSize, out nuint lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandle(string lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern nint GetProcAddress(nint hModule, string procName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateRemoteThread(nint hProcess, nint lpThreadAttributes, nuint dwStackSize, nint lpStartAddress, nint lpParameter, uint dwCreationFlags, out uint lpThreadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);

    private static void GrantUwpReadPermission(string dllPath)
    {
        try
        {
            var fileInfo = new FileInfo(dllPath);
            var security = fileInfo.GetAccessControl();
            var allAppPackages = new SecurityIdentifier("S-1-15-2-1");
            security.AddAccessRule(new FileSystemAccessRule(
                allAppPackages,
                FileSystemRights.ReadAndExecute,
                AccessControlType.Allow));
            fileInfo.SetAccessControl(security);
        }
        catch
        {
            // Non-fatal if already accessible or restricted
        }
    }

    public static (bool Success, string ErrorKey, int Pid) InjectIntoMinecraft(string dllPath)
    {
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
            return (false, "fileNotFound", -1);

        var target = Process.GetProcessesByName("Minecraft.Windows").FirstOrDefault();
        if (target == null)
            return (false, "mcNotRunning", -1);

        string fullPath = Path.GetFullPath(dllPath);
        GrantUwpReadPermission(fullPath);

        nint hProcess = nint.Zero;
        nint allocMem = nint.Zero;
        nint hThread = nint.Zero;

        try
        {
            uint access = PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION |
                          PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ;
            hProcess = OpenProcess(access, false, target.Id);
            if (hProcess == nint.Zero)
                return (false, "injectFailed", target.Id);

            byte[] pathBytes = Encoding.Unicode.GetBytes(fullPath + "\0");
            allocMem = VirtualAllocEx(hProcess, nint.Zero, (nuint)pathBytes.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (allocMem == nint.Zero)
                return (false, "injectFailed", target.Id);

            if (!WriteProcessMemory(hProcess, allocMem, pathBytes, (nuint)pathBytes.Length, out _))
                return (false, "injectFailed", target.Id);

            nint hKernel32 = GetModuleHandle("kernel32.dll");
            nint loadLibraryAddr = GetProcAddress(hKernel32, "LoadLibraryW");
            if (loadLibraryAddr == nint.Zero)
                return (false, "injectFailed", target.Id);

            hThread = CreateRemoteThread(hProcess, nint.Zero, 0, loadLibraryAddr, allocMem, 0, out _);
            if (hThread == nint.Zero)
                return (false, "injectFailed", target.Id);

            WaitForSingleObject(hThread, 4000);
            return (true, "", target.Id);
        }
        catch
        {
            return (false, "injectFailed", target.Id);
        }
        finally
        {
            if (hThread != nint.Zero) CloseHandle(hThread);
            if (allocMem != nint.Zero && hProcess != nint.Zero) VirtualFreeEx(hProcess, allocMem, 0, MEM_RELEASE);
            if (hProcess != nint.Zero) CloseHandle(hProcess);
        }
    }
}
