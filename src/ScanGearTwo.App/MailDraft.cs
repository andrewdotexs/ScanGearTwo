using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace ScanGearTwo.App
{
    /// <summary>
    /// A new message in the default mail program with files attached, left open for the user to write and send: Simple
    /// MAPI (MAPISendMailW with MAPI_DIALOG), which Outlook and Thunderbird answer. Nothing is sent from here.
    /// </summary>
    internal static class MailDraft
    {
        private const uint MapiLogonUi = 0x1, MapiDialog = 0x8;
        private const uint SuccessSuccess = 0, UserAbort = 1;

        /// <summary>
        /// Opens the draft on a thread of its own: some programs hold the call until their window closes.
        /// <paramref name="failed"/> gets the error code when the mail program cannot open one (called on that thread).
        /// </summary>
        public static void Open(IList<string> files, string subject, Action<uint> failed)
        {
            var thread = new Thread(() =>
            {
                uint r = Send(files, subject);
                if (r != SuccessSuccess && r != UserAbort) failed(r);
            }) { IsBackground = true, Name = "Bozza di posta" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private static uint Send(IList<string> files, string subject)
        {
            int size = Marshal.SizeOf(typeof(MapiFileDescW));
            IntPtr array = Marshal.AllocHGlobal(size * files.Count);
            try
            {
                for (int i = 0; i < files.Count; i++)
                    Marshal.StructureToPtr(new MapiFileDescW
                    {
                        Position = uint.MaxValue,
                        PathName = files[i],
                        FileName = Path.GetFileName(files[i]),
                    }, array + i * size, false);
                var message = new MapiMessageW { Subject = subject, FileCount = (uint)files.Count, Files = array };
                return MAPISendMailW(IntPtr.Zero, IntPtr.Zero, ref message, MapiLogonUi | MapiDialog, 0);
            }
            finally
            {
                for (int i = 0; i < files.Count; i++) Marshal.DestroyStructure(array + i * size, typeof(MapiFileDescW));
                Marshal.FreeHGlobal(array);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MapiMessageW
        {
            public uint Reserved;
            public string Subject;
            public string NoteText;
            public string MessageType;
            public string DateReceived;
            public string ConversationId;
            public uint Flags;
            public IntPtr Originator;
            public uint RecipCount;
            public IntPtr Recips;
            public uint FileCount;
            public IntPtr Files;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MapiFileDescW
        {
            public uint Reserved;
            public uint Flags;
            public uint Position;
            public string PathName;
            public string FileName;
            public IntPtr FileType;
        }

        [DllImport("mapi32.dll", CharSet = CharSet.Unicode)]
        private static extern uint MAPISendMailW(IntPtr session, IntPtr uiParam, ref MapiMessageW message, uint flags, uint reserved);
    }
}
