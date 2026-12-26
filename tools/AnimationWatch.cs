using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Sorcha.Tools
{
    // The reader behind Watch-GameAnimations.ps1: polls the game's scheduler objects through ReadProcessMemory and keeps
    // each one's last healthy bytes, so a damaged one can be told apart from what it was.
    public static class AnimationWatch
    {
        // Offsets in ffxiv_dx11.exe for the version the script names. The crashing loop (exe+1886C50) walks the lists at
        // the manager's +8 and +10, calls each object's third virtual function and follows its +28 to the next.
        private const long ManagerPointer = 0x2B07500;
        private const long ManagerVtable = 0x22EB630;
        private static readonly int[] ListHeads = { 0x08, 0x10 };
        private const int NextOffset = 0x28;
        private const int ObjectBytes = 0x100;
        private const int MaxObjects = 20000;

        // A list changes while it is read, so an object read mid-change can look damaged. Real damage stays linked.
        private const int DamageConfirmations = 5;
        private const int PollMilliseconds = 5;

        private sealed class Entry
        {
            public byte[] Healthy = Array.Empty<byte>();
            public long Vtable;
            public DateTime Since;
            public int LastWalk;
            public int BadReads;
        }

        public static string Run(int processId, string folder, int seconds, bool fullDump)
        {
            using var process = Process.GetProcessById(processId);
            var module = process.MainModule ?? throw new InvalidOperationException("The game's module is not readable.");
            var start = (long)module.BaseAddress;
            var end = start + module.ModuleMemorySize;
            var handle = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, processId);
            if (handle == IntPtr.Zero)
                throw new Win32Exception();
            try
            {
                if (!ReadPointer(handle, start + ManagerPointer, out var manager) || !ReadPointer(handle, manager, out var vtable)
                    || vtable != start + ManagerVtable)
                    throw new InvalidOperationException("The object manager is not where this game version keeps it.");

                using var events = new StreamWriter(Path.Combine(folder, "events.txt")) { AutoFlush = true };
                events.WriteLine("time          event    address           class (exe+)  lived");
                var objects = new Dictionary<long, Entry>();
                var clock = Stopwatch.StartNew();
                int walk = 0, most = 0, cut = 0;
                while (clock.Elapsed.TotalSeconds < seconds && !process.HasExited)
                {
                    walk++;
                    var complete = true;
                    long? damaged = null;
                    foreach (var head in ListHeads)
                        complete &= Walk(handle, manager + head, start, end, walk, objects, events, ref damaged);
                    if (damaged is { } address)
                        return Report(process, handle, folder, address, objects[address], start, end, events, fullDump);
                    if (complete)
                        most = Math.Max(most, DropGone(walk, start, objects, events));
                    else
                        cut++;
                    Thread.Sleep(PollMilliseconds);
                }
                return $"No damage in {clock.Elapsed.TotalSeconds:F0} s: {walk} reads ({cut} cut short), up to {most} objects at once."
                    + (process.HasExited ? " The game closed." : "");
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        // One list, front to back. False when it could not be followed to its end, so nothing missing from it counts as gone.
        private static bool Walk(IntPtr handle, long head, long start, long end, int walk, Dictionary<long, Entry> objects,
            StreamWriter events, ref long? damaged)
        {
            if (!ReadPointer(handle, head, out var address))
                return false;
            var bytes = new byte[ObjectBytes];
            for (var count = 0; address != 0; count++)
            {
                if (count == MaxObjects)
                    return false;
                // An object whose memory was given back is as damaged as an overwritten one.
                var readable = Read(handle, address, bytes);
                var vtable = BitConverter.ToInt64(bytes, 0);
                var healthy = readable && vtable >= start && vtable < end && (vtable & 7) == 0;
                if (!objects.TryGetValue(address, out var entry))
                    objects[address] = entry = new Entry { Since = DateTime.Now };
                if (entry.LastWalk == walk)
                    return false;
                entry.LastWalk = walk;
                if (!healthy)
                {
                    if (++entry.BadReads >= DamageConfirmations)
                        damaged ??= address;
                    // Its next pointer is as suspect as the rest of it.
                    return false;
                }
                entry.BadReads = 0;
                if (entry.Vtable != vtable)
                {
                    entry.Vtable = vtable;
                    entry.Since = DateTime.Now;
                    events.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  added    {address:X12}      {vtable - start:X}");
                }
                entry.Healthy = (byte[])bytes.Clone();
                address = BitConverter.ToInt64(bytes, NextOffset);
            }
            return true;
        }

        private static int DropGone(int walk, long start, Dictionary<long, Entry> objects, StreamWriter events)
        {
            var gone = new List<long>();
            foreach (var pair in objects)
            {
                if (pair.Value.LastWalk != walk)
                    gone.Add(pair.Key);
            }
            foreach (var address in gone)
            {
                var entry = objects[address];
                objects.Remove(address);
                if (entry.Vtable != 0)
                    events.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  removed  {address:X12}      {entry.Vtable - start:X}       {(DateTime.Now - entry.Since).TotalSeconds:F2} s");
            }
            return objects.Count;
        }

        private static string Report(Process process, IntPtr handle, string folder, long address, Entry entry, long start, long end,
            StreamWriter events, bool fullDump)
        {
            var now = new byte[ObjectBytes];
            var readable = Read(handle, address, now);
            var name = entry.Vtable == 0 ? "never seen healthy" : $"class exe+{entry.Vtable - start:X}, added {entry.Since:HH:mm:ss.fff}";
            events.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  DAMAGED  {address:X12}      {name}");
            var text = new StringBuilder()
                .AppendLine(CultureInfo.InvariantCulture, $"Object {address:X12}, {name}, found damaged {DateTime.Now:HH:mm:ss.fff}.")
                .AppendLine().AppendLine("While healthy:");
            Describe(text, handle, entry.Healthy, start, end);
            text.AppendLine().AppendLine(readable ? "Now:" : "Now: its memory is no longer readable.");
            if (readable)
                Describe(text, handle, now, start, end);
            File.WriteAllText(Path.Combine(folder, "damage.txt"), text.ToString());

            var result = $"Damaged object found: {name}.";
            if (!fullDump)
                return result;
            using var file = File.Create(Path.Combine(folder, "game.dmp"));
            return MiniDumpWriteDump(handle, process.Id, file.SafeFileHandle, FullMemoryDump, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero)
                ? $"{result} Full dump: {file.Length / 1e9:F1} GB."
                : $"{result} The full dump failed (error {Marshal.GetLastWin32Error()}).";
        }

        // Eight bytes a line; a pointer into the exe, or to an object whose class is in the exe, is named by its offset.
        private static void Describe(StringBuilder text, IntPtr handle, byte[] bytes, long start, long end)
        {
            for (var offset = 0; offset + 8 <= bytes.Length; offset += 8)
            {
                var value = BitConverter.ToInt64(bytes, offset);
                var note = value >= start && value < end ? $"  exe+{value - start:X}"
                    : value > 0x10000 && ReadPointer(handle, value, out var target) && target >= start && target < end ? $"  -> class exe+{target - start:X}"
                    : "";
                text.AppendLine(CultureInfo.InvariantCulture, $"  +{offset:X2}  {value:X16}{note}");
            }
        }

        private static bool ReadPointer(IntPtr handle, long address, out long value)
        {
            var bytes = new byte[8];
            var read = Read(handle, address, bytes);
            value = BitConverter.ToInt64(bytes, 0);
            return read;
        }

        private static bool Read(IntPtr handle, long address, byte[] bytes)
            => ReadProcessMemory(handle, (IntPtr)address, bytes, (IntPtr)bytes.Length, out var read) && read == (IntPtr)bytes.Length;

        private const int ProcessVmRead = 0x10;
        private const int ProcessQueryInformation = 0x400;

        // MiniDumpWithFullMemory, UnloadedModules, FullMemoryInfo and ThreadInfo.
        private const int FullMemoryDump = 0x2 | 0x20 | 0x800 | 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inherit, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr read);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("dbghelp.dll", SetLastError = true)]
        private static extern bool MiniDumpWriteDump(IntPtr process, int processId, SafeHandle file, int type, IntPtr exception,
            IntPtr userStream, IntPtr callback);
    }
}
