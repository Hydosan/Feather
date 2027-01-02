// The setup program uses this file too, so it's written for the older compiler that comes with Windows.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Feather
{
    /// <summary>Closes another Feather that's open. Windows asks it the way it does at sign-out, which every version listens to.</summary>
    internal static class OtherCopy
    {
        /// <returns>Whether it closed. It is never forced.</returns>
        public static bool Close(Process process)
        {
            uint session;
            if (RmStartSession(out session, 0, new StringBuilder(64)) != 0) return process.HasExited;
            try
            {
                var started = process.StartTime.ToFileTimeUtc();
                var which = new[] { new Unique { Id = process.Id, Low = (uint)(started & 0xFFFFFFFF), High = (uint)(started >> 32) } };
                if (RmRegisterResources(session, 0, IntPtr.Zero, 1, which, 0, IntPtr.Zero) == 0) RmShutdown(session, 0, IntPtr.Zero);
                return process.WaitForExit(5000);
            }
            catch (InvalidOperationException) { return true; } // It closed by itself just now.
            finally { RmEndSession(session); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Unique
        {
            public int Id;
            public uint Low, High;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmRegisterResources(uint session, uint files, IntPtr fileNames, uint processes, [In] Unique[] which, uint services, IntPtr serviceNames);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmShutdown(uint session, uint how, IntPtr progress);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint session);
    }
}
