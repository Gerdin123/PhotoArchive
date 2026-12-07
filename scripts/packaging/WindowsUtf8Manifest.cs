using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace PhotoArchive.Packaging
{
    // Build-time resource editing only: never load or execute vendor code.
    public static class WindowsUtf8Manifest
    {
        private delegate bool LanguageCallback(IntPtr module, IntPtr type, IntPtr name, ushort language, IntPtr parameter);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr module);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumResourceLanguages(IntPtr module, IntPtr type, IntPtr name, LanguageCallback callback, IntPtr parameter);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindResourceEx(IntPtr module, IntPtr type, IntPtr name, ushort language);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LockResource(IntPtr resource);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SizeofResource(IntPtr module, IntPtr resource);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr BeginUpdateResource(string path, bool deleteExisting);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool UpdateResource(IntPtr update, IntPtr type, IntPtr name, ushort language, byte[] bytes, uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EndUpdateResource(IntPtr update, bool discard);

        public static void Apply(string executable, string evidenceDirectory)
        {
            var resources = new Dictionary<ushort, byte[]>();
            var module = LoadLibraryEx(executable, IntPtr.Zero, 0x22); // data file + image resource
            if (module == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var languages = new List<ushort>();
                LanguageCallback callback = (m, t, n, language, p) => { languages.Add(language); return true; };
                if (!EnumResourceLanguages(module, (IntPtr)24, (IntPtr)1, callback, IntPtr.Zero) || languages.Count == 0)
                    throw new InvalidDataException("The pinned vendor executable must contain its original application manifest.");
                foreach (var language in languages)
                {
                    var resource = FindResourceEx(module, (IntPtr)24, (IntPtr)1, language);
                    var size = SizeofResource(module, resource);
                    if (resource == IntPtr.Zero || size == 0 || size > 1024 * 1024) throw new InvalidDataException("Invalid vendor manifest resource.");
                    var pointer = LockResource(LoadResource(module, resource));
                    if (pointer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                    var original = new byte[size];
                    Marshal.Copy(pointer, original, 0, original.Length);
                    Directory.CreateDirectory(evidenceDirectory);
                    WriteNew(Path.Combine(evidenceDirectory, language + ".original.xml"), original);
                    var updated = EnableUtf8(original);
                    WriteNew(Path.Combine(evidenceDirectory, language + ".utf8.xml"), updated);
                    resources.Add(language, updated);
                }
                GC.KeepAlive(callback);
            }
            finally { FreeLibrary(module); }
            var update = BeginUpdateResource(executable, false);
            if (update == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                foreach (var entry in resources)
                    if (!UpdateResource(update, (IntPtr)24, (IntPtr)1, entry.Key, entry.Value, (uint)entry.Value.Length))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                var finished = EndUpdateResource(update, false);
                update = IntPtr.Zero;
                if (!finished) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { if (update != IntPtr.Zero) EndUpdateResource(update, true); }
        }

        private static byte[] EnableUtf8(byte[] original)
        {
            var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (var input = new MemoryStream(original))
            using (var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                document.Load(reader);
            const string v1 = "urn:schemas-microsoft-com:asm.v1";
            const string v3 = "urn:schemas-microsoft-com:asm.v3";
            const string windows = "http://schemas.microsoft.com/SMI/2019/WindowsSettings";
            var root = document.DocumentElement;
            if (root == null || root.LocalName != "assembly" || root.NamespaceURI != v1) throw new InvalidDataException("Unexpected manifest schema.");
            var namespaces = new XmlNamespaceManager(document.NameTable);
            namespaces.AddNamespace("v3", v3); namespaces.AddNamespace("win", windows);
            var application = root.SelectSingleNode("v3:application", namespaces) ?? root.AppendChild(document.CreateElement("application", v3));
            var settings = application.SelectSingleNode("v3:windowsSettings", namespaces) ?? application.AppendChild(document.CreateElement("windowsSettings", v3));
            var codePage = settings.SelectSingleNode("win:activeCodePage", namespaces) ?? settings.AppendChild(document.CreateElement("activeCodePage", windows));
            codePage.InnerText = "UTF-8";
            using (var output = new MemoryStream())
            {
                using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.None }))
                    document.Save(writer);
                return output.ToArray();
            }
        }

        private static void WriteNew(string path, byte[] bytes)
        {
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) output.Write(bytes, 0, bytes.Length);
        }
    }
}
