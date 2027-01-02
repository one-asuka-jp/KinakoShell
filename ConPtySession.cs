using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Threading.Channels;

namespace KinakoShell;

public sealed class ConPtySession : IDisposable
{
    private IntPtr pseudoConsole;
    private SafeFileHandle inputWrite = new(IntPtr.Zero, true);
    private SafeFileHandle outputRead = new(IntPtr.Zero, true);
    private Process? process;
    private int disposed;
    private Task? outputReader;
    private readonly Channel<string> input = Channel.CreateBounded<string>(2048);
    public event Action<string>? OutputReceived;
    public event Action<string>? Finished;
    internal void StartLocal(ShellProfile profile, short columns, short rows)
    {
        if (!File.Exists(profile.Exe)) throw new FileNotFoundException(Ui.Get("ShellNotFoundRestartTheApp"));
        Launch(profile.Exe, profile.Command, columns, rows, profile.WorkingDirectory);
    }
    private void Launch(string exe,string command,short columns,short rows,string? cwd = null)
    {
        CreatePipePair(out var inputRead,out inputWrite);
        using(inputRead){
            CreatePipePair(out outputRead,out var outputWrite);
            using(outputWrite) Check(CreatePseudoConsole(new COORD(columns,rows),inputRead,outputWrite,0,out pseudoConsole));
        }
        process=StartIsolated(exe,command,cwd);
        var child=process;
        var reader=outputReader=Task.Run(ReadOutput);
        _=Task.Run(WriteLoop);
        _=Task.Run(async ()=>{
            try{
                await child.WaitForExitAsync();
                var code=child.ExitCode;
                Dispose();
                await reader; Finished?.Invoke(Ui.Get("ProcessExitedCode", code));
            }catch(Exception ex){if(disposed==0) Finished?.Invoke(ex.Message);}
        });
    }

    public void Resize(short cols,short rows){
        lock(input) if(pseudoConsole!=IntPtr.Zero) Check(ResizePseudoConsole(pseudoConsole,new COORD(cols,rows)));
    }

    public bool Send(string value)=>input.Writer.TryWrite(value);
    private async Task WriteLoop(){
        try{
            using var pipe=new FileStream(inputWrite,FileAccess.Write,4096,false);
            await foreach(var value in input.Reader.ReadAllAsync()){
                if(disposed!=0)break;
                pipe.Write(Encoding.UTF8.GetBytes(value));
                pipe.Flush();
            }
        }catch(Exception ex){if(disposed==0)Finished?.Invoke(ex.Message);}
    }

    private void ReadOutput(){
        try{
            using var pipe=new FileStream(outputRead,FileAccess.Read,4096,false);
            using var reader=new StreamReader(pipe,new UTF8Encoding(false),false);
            char[] chars=new char[8192];
            int count;
            while((count=reader.Read(chars,0,chars.Length))>0)
                OutputReceived?.Invoke(new string(chars,0,count));
        }catch(Exception ex){if(disposed==0)Finished?.Invoke(ex.Message);}
        finally { outputRead.Dispose(); }
    }

    public void Dispose(){
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        input.Writer.TryComplete();
        try{if(process is {HasExited:false})process.Kill(entireProcessTree:true);}
        catch(InvalidOperationException){}catch(Win32Exception){}
        process?.Dispose();
        inputWrite.Dispose();
        lock(input){
            if(pseudoConsole!=IntPtr.Zero)ClosePseudoConsole(pseudoConsole);
            pseudoConsole=IntPtr.Zero;
        }
        // Once started, the reader owns the pipe until EOF, including during shutdown.
        if(outputReader is null) outputRead.Dispose();
    }
    private static void CreatePipePair(out SafeFileHandle read, out SafeFileHandle write)
    {
        if (!CreatePipe(out var readHandle, out var writeHandle, IntPtr.Zero, 0)) ThrowLastError();
        read = new SafeFileHandle(readHandle, true); write = new SafeFileHandle(writeHandle, true);
    }

    private static void Check(int result) { Marshal.ThrowExceptionForHR(result); }
    private static void ThrowLastError() => throw new Win32Exception(Marshal.GetLastWin32Error());

    // A redirected parent can otherwise pass its own streams to the child instead of ConPTY.
    private static readonly object LaunchLock=new();
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool SetStdHandle(int id,IntPtr handle);
    private Process StartIsolated(string exe,string command,string? cwd)
    {
        lock(LaunchLock){
            var ids=new[]{-10,-11,-12};
            var old=ids.Select(GetStdHandle).ToArray();
            try{
                foreach(int id in ids)if(!SetStdHandle(id,IntPtr.Zero))ThrowLastError();
                return StartAttachedProcess(exe,command,cwd);
            }finally{
                for(int i=0;i<ids.Length;i++)SetStdHandle(ids[i],old[i]);
            }
        }
    }
    private Process StartAttachedProcess(string exe,string command,string? cwd)
    {
        var startup = new STARTUPINFOEX { StartupInfo = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFOEX>() } };
        var commandLine = new System.Text.StringBuilder(command);
        var attributeSize = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeSize);
        bool initialized = false; startup.lpAttributeList = Marshal.AllocHGlobal(attributeSize);
        try
        {
            if (!InitializeProcThreadAttributeList(startup.lpAttributeList, 1, 0, ref attributeSize)) ThrowLastError();
            initialized = true; var console = pseudoConsole;
            if (!UpdateProcThreadAttribute(startup.lpAttributeList, 0, PseudoConsoleAttribute, console, IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) ThrowLastError();
            if (!CreateProcess(exe, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                    ExtendedStartupInfoPresent | CreateUnicodeEnvironment, IntPtr.Zero, cwd,
                    ref startup, out var information)) ThrowLastError();
            CloseHandle(information.hThread);
            try
            {
                var child = Process.GetProcessById(information.dwProcessId);
                try
                {
                    // GetProcessById opens its handle lazily. Keep one for ExitCode
                    // before releasing CreateProcess's handle, even for a fast exit.
                    _ = child.SafeHandle;
                    return child;
                }
                catch { child.Dispose(); throw; }
            }
            finally { CloseHandle(information.hProcess); }
        }
        finally
        {
            if(initialized) DeleteProcThreadAttributeList(startup.lpAttributeList);
            Marshal.FreeHGlobal(startup.lpAttributeList);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly struct COORD(short x, short y) { public readonly short X = x; public readonly short Y = y; }
    [StructLayout(LayoutKind.Sequential)] private struct STARTUPINFO { public int cb; public string? reserved; public string? desktop; public string? title; public int x; public int y; public int xSize; public int ySize; public int xCountChars; public int yCountChars; public int fillAttribute; public int flags; public short showWindow; public short reserved2; public IntPtr reserved2Ptr; public IntPtr stdin; public IntPtr stdout; public IntPtr stderr; }
    [StructLayout(LayoutKind.Sequential)] private struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }
    [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { public IntPtr hProcess; public IntPtr hThread; public int dwProcessId; public int dwThreadId; }
    private const int ExtendedStartupInfoPresent = 0x00080000;
    private const int CreateUnicodeEnvironment = 0x00000400;
    private const nuint PseudoConsoleAttribute = 0x00020016;
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out IntPtr read, out IntPtr write, IntPtr attrs, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern int CreatePseudoConsole(COORD size, SafeHandle input, SafeHandle output, uint flags, out IntPtr console);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern int ResizePseudoConsole(IntPtr console, COORD size);
    [DllImport("kernel32.dll")] private static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nuint attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnedSize);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcess(string? applicationName, System.Text.StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, int flags, IntPtr environment, string? currentDirectory, ref STARTUPINFOEX startupInfo, out PROCESS_INFORMATION information);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
}



