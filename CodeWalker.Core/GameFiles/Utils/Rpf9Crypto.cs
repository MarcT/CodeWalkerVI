// RPF9 (GTA VI) table-of-contents / stream cipher by running the game's own
// compiled code in-process, instead of reimplementing its cipher.
//
// Technique credited to holdmysocks/SixNG (crates/sixng-core/src/gamecipher.rs,
// MIT/GPL-3.0, discovered independently by that project): map the game exe's
// PE image into fresh VirtualAlloc'd memory, patch its import table to a
// handful of local C-runtime stubs (memcpy/memmove/memset/memcmp/malloc/
// calloc/free) and a trap page for everything else, apply base relocations
// if needed, then call the exe's own block/stream cipher functions directly
// as function pointers. The T-tables stay wherever they live inside the
// exe's own .rdata, used in place by the exe's own code -- they never need
// to be located or extracted separately.
//
// Ported into CodeWalker on 2026-11-30 after reading SixNG's source and this
// project's own Rust (SixNG fork) and Python ports of the same technique;
// not an independent discovery. Fixed addresses below are SixNG's own,
// verified against the exact game_scarlett_master.exe build they were taken
// from: PE timestamp 0x6af783d4, image size 0xb06d000.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace CodeWalker.GameFiles
{
    public class Rpf9CryptoException : Exception
    {
        public Rpf9CryptoException(string message) : base(message) { }
    }

    public class Rpf9Crypto : IDisposable
    {
        // Fixed offsets (SixNG's gamecipher.rs; this exact game build only).
        private const uint OK = 0x24a187b9;
        private const long KEY_LIST = 0x66e5900;
        private const int KEY_COUNT = 0x18;
        private const byte KEY_FLAG = 2;
        private const long BLOCK_SETKEY = 0x55dc660;
        private const long BLOCK_SETIV = 0x55dba30;
        private const long BLOCK_DECRYPT = 0x55dbcf0;
        private const long STREAM_SETKEY = 0x55dc890;
        private const long STREAM_SETIV = 0x55dbf40;
        private const long STREAM_DECRYPT = 0x55dc010;
        private const long GAME_ALLOC = 0x90830;
        private const long GAME_FREE = 0xfc310;
        // (key id, address of the IV), header key selectors 1 and 4.
        private static readonly Dictionary<byte, (uint KeyId, long IvRva)> HeaderKeys = new Dictionary<byte, (uint, long)>
        {
            { 1, (1u, 0x62fd460) },
            { 4, (0x10000001u, 0x62fd470) },
        };

        private const uint MEM_COMMIT_RESERVE = 0x3000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_EXECUTE_READWRITE = 0x40;
        private const uint HEAP_ZERO_MEMORY = 8;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint allocType, uint protect);
        [DllImport("kernel32.dll")]
        private static extern bool VirtualFree(IntPtr addr, UIntPtr size, uint freeType);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetProcessHeap();
        [DllImport("kernel32.dll")]
        private static extern IntPtr HeapAlloc(IntPtr heap, uint flags, UIntPtr size);
        [DllImport("kernel32.dll")]
        private static extern bool HeapFree(IntPtr heap, uint flags, IntPtr p);

        // C runtime stubs the exe's cipher code imports; everything else
        // traps (0xCC) since the cipher routines never call anything beyond these.
        private delegate IntPtr MemCpyDelegate(IntPtr dst, IntPtr src, UIntPtr n);
        private delegate IntPtr MemSetDelegate(IntPtr dst, int v, UIntPtr n);
        private delegate int MemCmpDelegate(IntPtr a, IntPtr b, UIntPtr n);
        private delegate IntPtr MallocDelegate(UIntPtr n);
        private delegate IntPtr CallocDelegate(UIntPtr n, UIntPtr size);
        private delegate void FreeDelegate(IntPtr p);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint BlockSetKeyDelegate(IntPtr blob, IntPtr iv, out IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint BlockSetIvDelegate(IntPtr ctx, IntPtr iv);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint StreamSetKeyDelegate(IntPtr blob, IntPtr iv, UIntPtr ivLen, out IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint StreamSetIvDelegate(IntPtr ctx, IntPtr iv, UIntPtr ivLen);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint DecryptDelegate(IntPtr ctx, IntPtr inBuf, UIntPtr len, IntPtr outBuf);

        private IntPtr _base;
        private IntPtr _trap;
        private long _size;
        private readonly Dictionary<uint, long> _keys = new Dictionary<uint, long>();
        private readonly Dictionary<uint, IntPtr> _streamCtx = new Dictionary<uint, IntPtr>();

        // Keeps delegates alive: native code calls back into these for as
        // long as the mapped image can run.
        private MemCpyDelegate _memcpy, _memmove;
        private MemSetDelegate _memset;
        private MemCmpDelegate _memcmp;
        private MallocDelegate _malloc;
        private CallocDelegate _calloc;
        private FreeDelegate _free;

        private BlockSetKeyDelegate _blockSetKey;
        private BlockSetIvDelegate _blockSetIv;
        private DecryptDelegate _blockDecrypt;
        private StreamSetKeyDelegate _streamSetKey;
        private StreamSetIvDelegate _streamSetIv;
        private DecryptDelegate _streamDecrypt;

        private struct Section
        {
            public uint VA, VSize, RawOff, RawSize;
        }

        public Rpf9Crypto(string exePath)
        {
            byte[] data = File.ReadAllBytes(exePath);
            uint peOff = BitConverter.ToUInt32(data, 0x3c);
            if (data[0] != (byte)'M' || data[1] != (byte)'Z' || BitConverter.ToUInt32(data, (int)peOff) != 0x00004550)
                throw new Rpf9CryptoException("not a PE file");
            int opt = (int)peOff + 24;
            if (BitConverter.ToUInt16(data, opt) != 0x20b)
                throw new Rpf9CryptoException("not a 64-bit PE (no PE32+ optional header)");
            ulong imageBase = BitConverter.ToUInt64(data, opt + 24);
            uint imageSize = BitConverter.ToUInt32(data, opt + 56);
            uint stamp = BitConverter.ToUInt32(data, (int)peOff + 8);
            if (stamp != 0x6af783d4 || imageSize != 0xb06d000)
                throw new Rpf9CryptoException($"a different game build than these fixed offsets were taken from (stamp={stamp:x}, image_size={imageSize:x})");

            int nSections = BitConverter.ToUInt16(data, (int)peOff + 6);
            int table = opt + BitConverter.ToUInt16(data, (int)peOff + 20);
            var sections = new List<Section>();
            for (int i = 0; i < nSections; i++)
            {
                int o = table + i * 40;
                sections.Add(new Section
                {
                    VA = BitConverter.ToUInt32(data, o + 12),
                    VSize = BitConverter.ToUInt32(data, o + 8),
                    RawOff = BitConverter.ToUInt32(data, o + 20),
                    RawSize = BitConverter.ToUInt32(data, o + 16),
                });
            }
            int Off(long rva)
            {
                foreach (var s in sections)
                    if (s.VA <= rva && rva < s.VA + s.RawSize)
                        return (int)(s.RawOff + rva - s.VA);
                return -1;
            }

            long size = 0;
            foreach (var s in sections) size = Math.Max(size, s.VA + Math.Max(s.VSize, s.RawSize));
            size = Math.Max(size, imageSize);
            size = (size + 0xffff) & ~0xffffL;
            foreach (long rva in new[] { KEY_LIST + KEY_COUNT * 24, BLOCK_SETKEY, STREAM_SETKEY, GAME_FREE })
                if (rva >= size)
                    throw new Rpf9CryptoException("damaged (fixed offset outside the mapped image)");

            _size = size;
            _base = VirtualAlloc(new IntPtr((long)imageBase), (UIntPtr)size, MEM_COMMIT_RESERVE, PAGE_EXECUTE_READWRITE);
            if (_base == IntPtr.Zero)
                _base = VirtualAlloc(IntPtr.Zero, (UIntPtr)size, MEM_COMMIT_RESERVE, PAGE_EXECUTE_READWRITE);
            if (_base == IntPtr.Zero)
                throw new Rpf9CryptoException($"out of memory mapping the game executable ({size:x} bytes)");
            _trap = VirtualAlloc(IntPtr.Zero, (UIntPtr)0x1000, MEM_COMMIT_RESERVE, PAGE_EXECUTE_READWRITE);
            if (_trap == IntPtr.Zero)
            {
                VirtualFree(_base, UIntPtr.Zero, MEM_RELEASE);
                throw new Rpf9CryptoException("out of memory (trap page)");
            }
            for (int i = 0; i < 0x1000; i++) Marshal.WriteByte(_trap, i, 0xcc);

            foreach (var s in sections)
            {
                if (s.RawSize == 0) continue;
                Marshal.Copy(data, (int)s.RawOff, IntPtr.Add(_base, (int)s.VA), (int)s.RawSize);
            }

            void PutU64(long at, ulong v) => Marshal.WriteInt64(_base, (int)at, unchecked((long)v));
            ulong ReadU64(byte[] buf, int at) => BitConverter.ToUInt64(buf, at);

            ulong delta = unchecked((ulong)_base.ToInt64() - imageBase);
            if (delta != 0)
            {
                long relocRva = BitConverter.ToUInt32(data, opt + 112 + 5 * 8);
                long relocLen = BitConverter.ToUInt32(data, opt + 116 + 5 * 8);
                if (relocRva == 0)
                    throw new Rpf9CryptoException("cannot be loaded at another address (no relocation table)");
                int o = Off(relocRva);
                if (o < 0) throw new Rpf9CryptoException("damaged (bad relocation directory)");
                int end = o + (int)relocLen;
                while (o + 8 <= end)
                {
                    uint page = BitConverter.ToUInt32(data, o);
                    uint block = BitConverter.ToUInt32(data, o + 4);
                    if (block < 8) break;
                    for (int j = 0; j < (block - 8) / 2; j++)
                    {
                        ushort e = BitConverter.ToUInt16(data, o + 8 + j * 2);
                        if (e >> 12 == 10)
                        {
                            long at = page + (e & 0xfff);
                            ulong v = unchecked((ulong)Marshal.ReadInt64(_base, (int)at));
                            PutU64(at, v + delta);
                        }
                    }
                    o += (int)block;
                }
            }

            _memcpy = (d, s, n) => { CopyMemory(d, s, (int)n); return d; };
            _memmove = (d, s, n) => { CopyMemory(d, s, (int)n); return d; };
            _memset = (d, v, n) => { FillMemory(d, (byte)v, (int)n); return d; };
            _memcmp = (a, b, n) =>
            {
                int len = (int)n;
                byte[] ba = new byte[len], bb = new byte[len];
                Marshal.Copy(a, ba, 0, len);
                Marshal.Copy(b, bb, 0, len);
                for (int i = 0; i < len; i++) if (ba[i] != bb[i]) return ba[i] - bb[i];
                return 0;
            };
            IntPtr heap = GetProcessHeap();
            _malloc = n => HeapAlloc(heap, 0, (UIntPtr)Math.Max((ulong)n, 1));
            _calloc = (n, sz) => HeapAlloc(heap, HEAP_ZERO_MEMORY, (UIntPtr)Math.Max((ulong)n * (ulong)sz, 1));
            _free = p => { if (p != IntPtr.Zero) HeapFree(heap, 0, p); };

            var runtime = new Dictionary<string, IntPtr>
            {
                { "memcpy", Marshal.GetFunctionPointerForDelegate(_memcpy) },
                { "memmove", Marshal.GetFunctionPointerForDelegate(_memmove) },
                { "memset", Marshal.GetFunctionPointerForDelegate(_memset) },
                { "memcmp", Marshal.GetFunctionPointerForDelegate(_memcmp) },
                { "malloc", Marshal.GetFunctionPointerForDelegate(_malloc) },
                { "calloc", Marshal.GetFunctionPointerForDelegate(_calloc) },
                { "free", Marshal.GetFunctionPointerForDelegate(_free) },
            };

            long importsRva = BitConverter.ToUInt32(data, opt + 112 + 1 * 8);
            int io = Off(importsRva);
            while (true)
            {
                uint lookup = BitConverter.ToUInt32(data, io);
                uint nameRva = BitConverter.ToUInt32(data, io + 12);
                uint thunks = BitConverter.ToUInt32(data, io + 16);
                if (nameRva == 0) break;
                int namesOff = Off(lookup != 0 ? lookup : thunks);
                int i = 0;
                while (true)
                {
                    ulong v = ReadU64(data, namesOff + i * 8);
                    if (v == 0) break;
                    IntPtr target = _trap;
                    if ((v >> 63) == 0)
                    {
                        int s = Off((long)(v & 0x7fffffff) + 2);
                        int end2 = s;
                        while (data[end2] != 0) end2++;
                        string name = System.Text.Encoding.ASCII.GetString(data, s, end2 - s);
                        if (runtime.TryGetValue(name, out var t)) target = t;
                    }
                    PutU64(thunks + i * 8, unchecked((ulong)target.ToInt64()));
                    i++;
                }
                io += 20;
            }

            // jmp [rip+0]; <address> at the game's own allocator entry points.
            void PatchThunk(long rva, IntPtr target)
            {
                var image = _base;
                Marshal.WriteByte(image, (int)rva + 0, 0xff);
                Marshal.WriteByte(image, (int)rva + 1, 0x25);
                Marshal.WriteInt32(image, (int)rva + 2, 0);
                Marshal.WriteInt64(image, (int)rva + 6, target.ToInt64());
            }
            PatchThunk(GAME_ALLOC, Marshal.GetFunctionPointerForDelegate(_malloc));
            PatchThunk(GAME_FREE, Marshal.GetFunctionPointerForDelegate(_free));

            int keyListOff = Off(KEY_LIST);
            if (keyListOff < 0)
                throw new Rpf9CryptoException("damaged (key list RVA not in any section)");
            for (int i = 0; i < KEY_COUNT; i++)
            {
                int o = keyListOff + i * 24;
                ulong k = ReadU64(data, o);
                ulong p = ReadU64(data, o + 8);
                ulong n = ReadU64(data, o + 16);
                ulong rva = unchecked(p - imageBase);
                if (rva + n > (ulong)size)
                    throw new Rpf9CryptoException("damaged (key table entry out of range)");
                if ((byte)(k >> 24) == KEY_FLAG)
                    _keys[(uint)(k >> 32)] = (long)rva;
            }

            _blockSetKey = Marshal.GetDelegateForFunctionPointer<BlockSetKeyDelegate>(IntPtr.Add(_base, (int)BLOCK_SETKEY));
            _blockSetIv = Marshal.GetDelegateForFunctionPointer<BlockSetIvDelegate>(IntPtr.Add(_base, (int)BLOCK_SETIV));
            _blockDecrypt = Marshal.GetDelegateForFunctionPointer<DecryptDelegate>(IntPtr.Add(_base, (int)BLOCK_DECRYPT));
            _streamSetKey = Marshal.GetDelegateForFunctionPointer<StreamSetKeyDelegate>(IntPtr.Add(_base, (int)STREAM_SETKEY));
            _streamSetIv = Marshal.GetDelegateForFunctionPointer<StreamSetIvDelegate>(IntPtr.Add(_base, (int)STREAM_SETIV));
            _streamDecrypt = Marshal.GetDelegateForFunctionPointer<DecryptDelegate>(IntPtr.Add(_base, (int)STREAM_DECRYPT));
        }

        private static void CopyMemory(IntPtr dst, IntPtr src, int n)
        {
            byte[] buf = new byte[n];
            Marshal.Copy(src, buf, 0, n);
            Marshal.Copy(buf, 0, dst, n);
        }
        private static void FillMemory(IntPtr dst, byte v, int n)
        {
            byte[] buf = new byte[n];
            for (int i = 0; i < n; i++) buf[i] = v;
            Marshal.Copy(buf, 0, dst, n);
        }

        /// <summary>Every key id found in the mapped exe's own key table (not
        /// keys.bin -- this reads straight from the game's own KEY_LIST, same
        /// as SixNG's gamecipher.rs). The real payload/TOC key is not named by
        /// the archive header's `key_id` field (confirmed unreliable by forge9's
        /// own research): brute force over these, same as forge9's `Archive::open`.</summary>
        public IEnumerable<uint> KeyIds => _keys.Keys;

        private IntPtr KeyPtr(uint keyId)
        {
            if (!_keys.TryGetValue(keyId, out var rva))
                throw new Rpf9CryptoException($"key id {keyId:x8} is not in the game executable");
            return IntPtr.Add(_base, (int)rva);
        }

        /// <summary>selector 1 or 4, matching forge9's documented header key ids.</summary>
        public IntPtr HeaderKey(byte selector)
        {
            if (!HeaderKeys.TryGetValue(selector, out var entry))
                throw new Rpf9CryptoException($"header key selector {selector} is not supported");
            byte[] iv = new byte[16];
            Marshal.Copy(IntPtr.Add(_base, (int)entry.IvRva), iv, 0, 16);
            return BlockKey(entry.KeyId, iv);
        }

        public IntPtr BlockKey(uint keyId, byte[] iv)
        {
            IntPtr blob = KeyPtr(keyId);
            IntPtr ivPtr = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.Copy(iv, 0, ivPtr, 16);
                uint r = _blockSetKey(blob, ivPtr, out IntPtr ctx);
                if (r != OK || ctx == IntPtr.Zero)
                    throw new Rpf9CryptoException($"the game refused key id {keyId:x8} ({r:x8})");
                return ctx;
            }
            finally { Marshal.FreeHGlobal(ivPtr); }
        }

        /// <summary>Restart an existing block-cipher context's chain with a fresh IV.</summary>
        public void BlockReset(IntPtr ctx, byte[] iv)
        {
            IntPtr ivPtr = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.Copy(iv, 0, ivPtr, 16);
                uint r = _blockSetIv(ctx, ivPtr);
                if (r != OK)
                    throw new Rpf9CryptoException($"the game's cipher failed to restart ({r:x8})");
            }
            finally { Marshal.FreeHGlobal(ivPtr); }
        }

        public void BlockDecrypt(IntPtr ctx, byte[] buf)
        {
            int n = buf.Length & ~15;
            if (n == 0) return;
            IntPtr inPtr = Marshal.AllocHGlobal(n);
            IntPtr outPtr = Marshal.AllocHGlobal(n);
            try
            {
                Marshal.Copy(buf, 0, inPtr, n);
                uint r = _blockDecrypt(ctx, inPtr, (UIntPtr)n, outPtr);
                if (r != OK)
                    throw new Rpf9CryptoException($"the game's cipher failed ({r:x8})");
                Marshal.Copy(outPtr, buf, 0, n);
            }
            finally
            {
                Marshal.FreeHGlobal(inPtr);
                Marshal.FreeHGlobal(outPtr);
            }
        }

        public void StreamDecrypt(uint keyId, byte[] iv, byte[] buf)
        {
            if (buf.Length == 0) return;
            IntPtr ivPtr = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.Copy(iv, 0, ivPtr, Math.Min(iv.Length, 16));
                IntPtr ctx;
                if (_streamCtx.TryGetValue(keyId, out ctx))
                {
                    uint r = _streamSetIv(ctx, ivPtr, (UIntPtr)16);
                    if (r != OK) throw new Rpf9CryptoException($"the game's cipher failed to restart ({r:x8})");
                }
                else
                {
                    IntPtr blob = KeyPtr(keyId);
                    uint r = _streamSetKey(blob, ivPtr, (UIntPtr)16, out ctx);
                    if (r != OK || ctx == IntPtr.Zero)
                        throw new Rpf9CryptoException($"the game refused key id {keyId:x8} ({r:x8})");
                    _streamCtx[keyId] = ctx;
                }
                int n = buf.Length;
                IntPtr inPtr = Marshal.AllocHGlobal(n);
                IntPtr outPtr = Marshal.AllocHGlobal(n);
                try
                {
                    Marshal.Copy(buf, 0, inPtr, n);
                    uint r = _streamDecrypt(ctx, inPtr, (UIntPtr)n, outPtr);
                    if (r != OK) throw new Rpf9CryptoException($"the game's cipher failed ({r:x8})");
                    Marshal.Copy(outPtr, buf, 0, n);
                }
                finally
                {
                    Marshal.FreeHGlobal(inPtr);
                    Marshal.FreeHGlobal(outPtr);
                }
            }
            finally { Marshal.FreeHGlobal(ivPtr); }
        }

        public void Dispose()
        {
            if (_base != IntPtr.Zero) { VirtualFree(_base, UIntPtr.Zero, MEM_RELEASE); _base = IntPtr.Zero; }
            if (_trap != IntPtr.Zero) { VirtualFree(_trap, UIntPtr.Zero, MEM_RELEASE); _trap = IntPtr.Zero; }
        }
    }
}
