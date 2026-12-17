// MW3 Singleplayer Trainer - iw5sp.exe (32 bits 2011 e 64 bits 2026)
// F5 God mode | F6 Municao e granadas | F7 Sprint | F8 Sem tranco ao levar tiro | F9 Super pulo
// Funciona localizando os dvars do engine na memoria pelo nome (independe de versao/offset fixo).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

static class Native
{
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
    [DllImport("kernel32.dll")]
    public static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI mbi, IntPtr len);
    [DllImport("kernel32.dll")] public static extern bool IsWow64Process(IntPtr h, out bool wow64);
    [DllImport("kernel32.dll")] public static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, IntPtr size, uint prot, out uint old);
    [DllImport("psapi.dll")] public static extern bool EnumProcessModulesEx(IntPtr h, [Out] IntPtr[] mods, int cb, out int needed, uint filter);
    [DllImport("psapi.dll", CharSet = CharSet.Unicode)] public static extern int GetModuleBaseName(IntPtr h, IntPtr mod, StringBuilder name, int size);
    [DllImport("psapi.dll")] public static extern bool GetModuleInformation(IntPtr h, IntPtr mod, out MODINFO info, int cb);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);

    [StructLayout(LayoutKind.Sequential)]
    public struct MBI
    {
        public IntPtr BaseAddress, AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State, Protect, Type;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct MODINFO { public IntPtr BaseOfDll; public uint SizeOfImage; public IntPtr EntryPoint; }

    public const uint MEM_COMMIT = 0x1000, PAGE_GUARD = 0x100, PAGE_NOACCESS = 0x01;
    public const uint RW_MASK = 0x04 | 0x08 | 0x40 | 0x80; // RW, WRITECOPY, EXEC_RW, EXEC_WRITECOPY
}

class Dvar
{
    public string Name;
    public long Addr;       // endereco do dvar_t
    public byte Type;       // 0=bool 1=float 5=int ...
    public long NamePtr;    // ponteiro do nome (para validar se o dvar continua no lugar)
    // 64 bits: constantes do codigo que substituiram o dvar (endereco, fator: constante = valor * fator)
    public List<KeyValuePair<long, float>> Consts = new List<KeyValuePair<long, float>>();
    public int ValueOff = 0x10;  // dvar_t.current: 0xC no IW5 32 bits, 0x10 no IW5 64 bits
    public long ValueAddr { get { return Addr + ValueOff; } }
}

// Funciona com o iw5sp.exe de 32 bits (2011) e com o de 64 bits (2026).
//   32 bits: name@0 (4B), flags@4, type@8, modified@9, current@0xC (sem description, 0x4C bytes)
//   64 bits: name@0 (8B), flags@8, type@0xC, modified@0xD, current@0x10
class Game
{
    public Process Proc;
    public IntPtr H;
    public bool Is64;
    public long ModBase, ModEnd;
    public Dictionary<string, Dvar> Dvars = new Dictionary<string, Dvar>();

    int PtrSize { get { return Is64 ? 8 : 4; } }
    long MaxAddr { get { return Is64 ? 0x7FFFFFFF0000L : 0x7FFF0000L; } }

    public bool Alive { get { try { return Proc != null && !Proc.HasExited; } catch { return false; } } }

    // Detecta 32/64 bits e acha o modulo principal (funciona mesmo com o trainer em 64 bits e o jogo em 32).
    public bool Init(string exeName)
    {
        bool wow64;
        if (!Environment.Is64BitOperatingSystem) Is64 = false;
        else Is64 = Native.IsWow64Process(H, out wow64) && !wow64;
        if (Is64 && !Environment.Is64BitProcess) return false; // trainer 32 bits nao consegue ler jogo 64 bits
        var mods = new IntPtr[1024]; int needed;
        if (!Native.EnumProcessModulesEx(H, mods, mods.Length * IntPtr.Size, out needed, 3)) return false;
        int n = Math.Min(mods.Length, needed / IntPtr.Size);
        var sb = new StringBuilder(260);
        for (int i = 0; i < n; i++)
        {
            sb.Length = 0;
            Native.GetModuleBaseName(H, mods[i], sb, sb.Capacity);
            if (!string.Equals(sb.ToString(), exeName, StringComparison.OrdinalIgnoreCase)) continue;
            Native.MODINFO mi;
            if (!Native.GetModuleInformation(H, mods[i], out mi, Marshal.SizeOf(typeof(Native.MODINFO)))) return false;
            ModBase = mi.BaseOfDll.ToInt64(); ModEnd = ModBase + mi.SizeOfImage;
            return true;
        }
        return false;
    }

    public byte[] Read(long addr, int size)
    {
        var b = new byte[size]; IntPtr r;
        return Native.ReadProcessMemory(H, (IntPtr)addr, b, (IntPtr)size, out r) && r.ToInt64() == size ? b : null;
    }
    public bool Write(long addr, byte[] data)
    {
        IntPtr w; return Native.WriteProcessMemory(H, (IntPtr)addr, data, (IntPtr)data.Length, out w);
    }
    long ReadPtr(byte[] b, int i) { return Is64 ? BitConverter.ToInt64(b, i) : (long)(uint)BitConverter.ToInt32(b, i); }

    const int CHUNK = 4 * 1024 * 1024;

    public void ForEachChunkPub(long lo, long hi, bool w, int o, Action<long, byte[], int> fn) { ForEachChunk(lo, hi, w, o, fn); }

    // Percorre a memoria do processo em blocos de ate 4MB (sem carregar tudo de uma vez).
    void ForEachChunk(long lo, long hi, bool writableOnly, int overlap, Action<long, byte[], int> fn)
    {
        long addr = Math.Max(0x10000, lo);
        Native.MBI m;
        var buf = new byte[CHUNK + overlap];
        while (addr < hi && Native.VirtualQueryEx(H, (IntPtr)addr, out m, (IntPtr)Marshal.SizeOf(typeof(Native.MBI))) != IntPtr.Zero)
        {
            long rbase = m.BaseAddress.ToInt64(), size = m.RegionSize.ToInt64();
            if (size <= 0) break;
            if (m.State == Native.MEM_COMMIT && (m.Protect & Native.PAGE_GUARD) == 0 &&
                (m.Protect & Native.PAGE_NOACCESS) == 0 && m.Protect != 0 &&
                (!writableOnly || (m.Protect & Native.RW_MASK) != 0))
            {
                long start = Math.Max(rbase, lo), end = Math.Min(rbase + size, hi);
                for (long p = start; p < end; p += CHUNK)
                {
                    int len = (int)Math.Min(CHUNK + overlap, end - p);
                    IntPtr r;
                    if (Native.ReadProcessMemory(H, (IntPtr)p, buf, (IntPtr)len, out r) && r.ToInt64() > 0) fn(p, buf, (int)r.ToInt64());
                }
            }
            addr = rbase + size;
        }
    }

    bool ReadableString(long ptr)
    {
        if (ptr < 0x10000) return false;
        var b = Read(ptr, 4);
        if (b == null) return false;
        foreach (var c in b) { if (c == 0) return true; if (c < 0x20 || c > 0x7E) return false; }
        return true;
    }

    bool TryMatch(long a, string name, out Dvar d)
    {
        d = null;
        var hdr = Read(a, 0x14);
        if (hdr == null) return false;
        byte t = hdr[0xC];
        int voff = 0x10;
        if (Is64)
        {
            if (t > 10 || hdr[0xD] > 1 || hdr[0xE] != 0 || hdr[0xF] != 0) return false;   // padding antes de current
        }
        else
        {
            t = hdr[8]; voff = 0xC;
            if (t > 10 || hdr[9] > 1 || hdr[10] != 0 || hdr[11] != 0) return false;
        }
        d = new Dvar { Name = name, Addr = a, Type = t, NamePtr = ReadPtr(hdr, 0), ValueOff = voff };
        return true;
    }

    public bool StillValid(Dvar d)
    {
        var b = Read(d.Addr, PtrSize);
        return b != null && ReadPtr(b, 0) == d.NamePtr;
    }

    // Procura os dvars pedidos (somente no modulo, para ser rapido) sem mexer em Dvars. Usado em segundo plano.
    public Dictionary<string, Dvar> FindInModule(ICollection<string> names)
    {
        var tmp = new Game { Proc = Proc, H = H, Is64 = Is64, ModBase = ModBase, ModEnd = ModEnd };
        tmp.Resolve(names, false);
        return tmp.Dvars;
    }

    // Localiza os dvars pedidos. Retorna mensagem de erro ou null.
    public string Resolve(ICollection<string> names) { return Resolve(names, true); }
    public string Resolve(ICollection<string> names, bool fullFallback)
    {
        // 1) enderecos das strings "nome\0" dentro do executavel (o nome pode ser sufixo de outra string)
        var needles = new Dictionary<string, byte[]>();
        foreach (var n in names) needles[n] = Encoding.ASCII.GetBytes(n + "\0");
        var strToName = new Dictionary<long, string>();
        ForEachChunk(ModBase, ModEnd, false, 64, (baseAddr, buf, len) =>
        {
            for (int i = 0; i < len; i++)
            {
                foreach (var kv in needles)
                {
                    var nd = kv.Value;
                    if (buf[i] != nd[0] || i + nd.Length > len) continue;
                    int j = 1;
                    while (j < nd.Length && buf[i + j] == nd[j]) j++;
                    if (j == nd.Length) strToName[baseAddr + i] = kv.Key;
                }
            }
        });

        // 2) ponteiros para essas strings em memoria gravavel => dvar_t.name
        int step = PtrSize;
        Action<long, long> scanPtrs = (lo, hi) => ForEachChunk(lo, hi, true, 0, (baseAddr, buf, len) =>
        {
            for (int i = 0; i + step <= len; i += step)
            {
                string name;
                if (!strToName.TryGetValue(ReadPtr(buf, i), out name) || Dvars.ContainsKey(name)) continue;
                Dvar d;
                if (TryMatch(baseAddr + i, name, out d)) Dvars[name] = d;
            }
        });
        scanPtrs(ModBase, ModEnd);                                                   // dvarPool fica no .data do exe
        if (fullFallback && Dvars.Count == 0) scanPtrs(0x10000, MaxAddr);           // fallback: memoria inteira

        var missing = new List<string>();
        foreach (var n in names) if (!Dvars.ContainsKey(n)) missing.Add(n);
        if (strToName.Count == 0) return "Strings dos dvars nao encontradas no executavel.";
        return missing.Count == 0 ? null : "Nao encontrados: " + string.Join(", ", missing.ToArray());
    }

    // Escreve em memoria somente-leitura (constantes do executavel), restaurando a protecao depois.
    public bool WriteProtected(long addr, byte[] data)
    {
        uint old, tmp;
        if (!Native.VirtualProtectEx(H, (IntPtr)addr, (IntPtr)data.Length, 0x40, out old)) return false; // EXECUTE_READWRITE
        bool ok = Write(addr, data);
        Native.VirtualProtectEx(H, (IntPtr)addr, (IntPtr)data.Length, old, out tmp);
        return ok;
    }

    // Grava o valor no dvar e, se houver, nas constantes "embutidas" no codigo (versao 64 bits).
    public void WriteValue(Dvar d, byte[] data)
    {
        Write(d.ValueAddr, data);
        if (d.Consts.Count == 0 || data.Length != 4) return;
        float v = BitConverter.ToSingle(data, 0);
        foreach (var c in d.Consts) WriteProtected(c.Key, BitConverter.GetBytes(v * c.Value));
    }

    // Na versao 64 bits o compilador trocou alguns dvars por constantes float no codigo: o dvar existe mas
    // ninguem le. Ex.: jump_height (39) virou 39.0 (checagens de altura) e 78.0 (= 2*39, na velocidade do
    // pulo: v^2 = gravidade * 78). Localiza essas constantes com seguranca:
    //  1) acha o global com o ponteiro do dvar e o "mov [global], rax" do registro;
    //  2) perto do registro, procura instrucoes SSE que leem um float igual a padrao * fator (fator 1 ou 2);
    //  3) so aceita se TODAS as referencias a constante estiverem nessa mesma regiao do codigo.
    public void FindBakedConstants(ICollection<string> names)
    {
        if (!Is64) return;
        var targets = new List<Dvar>();
        foreach (var n in names) { Dvar d; if (Dvars.TryGetValue(n, out d) && d.Type == 1 && d.Consts.Count == 0) targets.Add(d); }
        if (targets.Count == 0) return;
        var mod = new byte[ModEnd - ModBase];
        for (long o = 0; o < mod.Length; o += 0x1000) { var b = Read(ModBase + o, 0x1000); if (b != null) Array.Copy(b, 0, mod, o, 0x1000); }
        const int WIN = 0x600;
        float[] factors = { 1f, 2f };
        foreach (var d in targets)
        {
            var hdr = Read(d.Addr, 0x40);
            if (hdr == null) continue;
            float def = BitConverter.ToSingle(hdr, 0x30);           // reset (valor padrao)
            if (def == 0) continue;
            // 1) global com o ponteiro do dvar
            long glob = -1;
            for (int i = 0; i + 8 <= mod.Length; i += 8) if (BitConverter.ToInt64(mod, i) == d.Addr) { glob = ModBase + i; break; }
            if (glob < 0) continue;
            long reg = -1;
            for (int i = 0; i + 7 <= mod.Length; i++)
                if (mod[i] == 0x48 && mod[i + 1] == 0x89 && mod[i + 2] == 0x05 && ModBase + i + 7 + BitConverter.ToInt32(mod, i + 3) == glob) { reg = i; break; }
            if (reg < 0) continue;
            // Se o codigo le o global ("mov reg,[rip+global]"), o dvar ainda e usado: nao ha constante a trocar.
            bool used = false;
            for (int i = 3; i + 4 <= mod.Length && !used; i++)
                if ((mod[i - 3] & 0xF8) == 0x48 && mod[i - 2] == 0x8B && (mod[i - 1] & 0xC7) == 0x05 &&
                    ModBase + i + 4 + BitConverter.ToInt32(mod, i) == glob) used = true;
            if (used) continue;
            long lo = Math.Max(0, reg - WIN), hi = reg + 0x40;
            foreach (var fac in factors)
            {
                int bits = BitConverter.ToInt32(BitConverter.GetBytes(def * fac), 0);
                // 2) constantes lidas por SSE (F3 [REX] 0F xx modrm-rip disp32) perto do registro
                var cands = new HashSet<long>();
                for (long i = lo; i < hi && i + 9 < mod.Length; i++)
                {
                    long j = i; if (mod[j] != 0xF3) continue; j++;
                    if ((mod[j] & 0xF0) == 0x40) j++;
                    if (mod[j] != 0x0F) continue; j += 2;
                    if ((mod[j] & 0xC7) != 0x05) continue;
                    long c = j + 5 + BitConverter.ToInt32(mod, (int)j + 1);
                    if (c >= 0 && c + 4 <= mod.Length && BitConverter.ToInt32(mod, (int)c) == bits) cands.Add(c);
                }
                // 3) todas as referencias RIP-relativas exatas a constante tem que estar na janela
                foreach (var c in cands)
                {
                    int inside = 0, outside = 0;
                    for (int i = 1; i + 4 <= mod.Length; i++)
                    {
                        if ((mod[i - 1] & 0xC7) != 0x05) continue;
                        if (i + 4 + BitConverter.ToInt32(mod, i) != c) continue;   // sem imediato apos o disp (SSE)
                        if (i >= lo && i < hi) inside++; else outside++;
                    }
                    if (outside == 0 && inside >= 1) d.Consts.Add(new KeyValuePair<long, float>(ModBase + c, fac));
                }
            }
        }
    }

    // ---- Sem dano de queda (padrao do IW4/IW5 64 bits; se o padrao nao existir, nao faz nada) ----
    // No 64 bits bg_fallDamageMinHeight/MaxHeight viraram constantes compartilhadas (200/350) e a morte por
    // queda alta ignora o god mode. O codigo de queda tem 2 blocos iguais:
    //   movss xmm1,[min] ; comiss xmm1,xmm6 ; jae SEM_DANO ; test al,1 ; jnz .. ; cmp [rdi+4],6 ; jge .. ; comiss xmm6,[max]
    // Trocamos o "jae" (73) por "jmp" (EB): a queda nunca causa dano. Restauramos ao desligar.
    public List<long> FallPatches = new List<long>();
    bool fallPatched;

    public void FindFallPatches()
    {
        FallPatches.Clear();
        if (!Is64) return;
        var mod = new byte[ModEnd - ModBase];
        for (long o = 0; o < mod.Length; o += 0x1000) { var b = Read(ModBase + o, 0x1000); if (b != null) Array.Copy(b, 0, mod, o, 0x1000); }
        var found = new List<long>();
        for (int i = 8; i + 22 < mod.Length; i++)
        {
            // F3 0F 10 0D d32 | 0F 2F CE | 73 r8 | A8 01 | 75 r8 | 83 7F 04 06 | 7D r8 | 0F 2F 35 d32
            if (mod[i] != 0x0F || mod[i + 1] != 0x2F || mod[i + 2] != 0xCE || (mod[i + 3] != 0x73 && mod[i + 3] != 0xEB)) continue; // EB = ja aplicado antes
            if (mod[i + 5] != 0xA8 || mod[i + 6] != 0x01 || mod[i + 7] != 0x75) continue;
            if (mod[i + 9] != 0x83 || mod[i + 10] != 0x7F || mod[i + 11] != 0x04 || mod[i + 12] != 0x06 || mod[i + 13] != 0x7D) continue;
            if (mod[i + 15] != 0x0F || mod[i + 16] != 0x2F || mod[i + 17] != 0x35) continue;
            if (mod[i - 8] != 0xF3 || mod[i - 7] != 0x0F || mod[i - 6] != 0x10 || mod[i - 5] != 0x0D) continue;
            long cMin = i + BitConverter.ToInt32(mod, i - 4), cMax = i + 22 + BitConverter.ToInt32(mod, i + 18);
            if (cMin < 0 || cMin + 4 > mod.Length || cMax < 0 || cMax + 4 > mod.Length) continue;
            float mn = BitConverter.ToSingle(mod, (int)cMin), mx = BitConverter.ToSingle(mod, (int)cMax);
            if (!(mn >= 32 && mn < mx && mx <= 2000)) continue;                  // alturas plausiveis de queda
            found.Add(ModBase + i + 3);
        }
        // Variante do MW3 64 bits (mesma logica, outros registradores; min/max carregados antes em xmm2/xmm0):
        //   comiss xmm2,xmm6 ; jae SEM_DANO ; test cl,1 ; jnz .. ; cmp [rdi+4],6 ; jge .. ; comiss xmm6,xmm0
        for (int i = 0x50; i + 19 < mod.Length; i++)
        {
            if (mod[i] != 0x0F || mod[i + 1] != 0x2F || mod[i + 2] != 0xD6 || (mod[i + 3] != 0x73 && mod[i + 3] != 0xEB)) continue;
            if (mod[i + 5] != 0xF6 || mod[i + 6] != 0xC1 || mod[i + 7] != 0x01 || mod[i + 8] != 0x75) continue;
            if (mod[i + 10] != 0x83 || mod[i + 11] != 0x7F || mod[i + 12] != 0x04 || mod[i + 13] != 0x06 || mod[i + 14] != 0x7D) continue;
            if (mod[i + 16] != 0x0F || mod[i + 17] != 0x2F || mod[i + 18] != 0xF0) continue;
            // antes: movss xmm2,[min] e movss xmm0,[max] (F3 0F 10 15/05 disp32) com alturas plausiveis
            float mn = 0, mx = 0;
            for (int j = i - 0x50; j < i; j++)
            {
                if (mod[j] != 0xF3 || mod[j + 1] != 0x0F || mod[j + 2] != 0x10 || (mod[j + 3] != 0x15 && mod[j + 3] != 0x05)) continue;
                long c = j + 8 + BitConverter.ToInt32(mod, j + 4);
                if (c < 0 || c + 4 > mod.Length) continue;
                float v = BitConverter.ToSingle(mod, (int)c);
                if (mod[j + 3] == 0x15) mn = v; else mx = v;
            }
            if (!(mn >= 32 && mn < mx && mx <= 2000)) continue;
            found.Add(ModBase + i + 3);
        }
        if (found.Count >= 1 && found.Count <= 4) FallPatches = found;       // padrao inesperado: nao mexe
        foreach (var a in FallPatches) if (mod[a - ModBase] == 0xEB) fallPatched = true; // trainer anterior fechou sem restaurar
    }

    public void SetNoFallDamage(bool on)
    {
        if (on == fallPatched || FallPatches.Count == 0) return;
        foreach (var a in FallPatches)
        {
            var cur = Read(a, 1);
            if (cur == null || (cur[0] != 0x73 && cur[0] != 0xEB)) continue;     // so toca no byte esperado
            WriteProtected(a, new byte[] { (byte)(on ? 0xEB : 0x73) });
        }
        fallPatched = on;
    }

    // Codifica o valor conforme o tipo do dvar (0=bool, 1=float, 5=int)
    public byte[] Encode(Dvar d, double v)
    {
        if (d.Type == 0) return new byte[] { (byte)(v != 0 ? 1 : 0) };
        if (d.Type == 5) return BitConverter.GetBytes((int)v);
        return BitConverter.GetBytes((float)v);
    }
    public int Size(Dvar d) { return d.Type == 0 ? 1 : 4; }
}

// Municao infinita: o MW3 nao tem player_sustainAmmo, entao localizamos as tabelas de municao do
// playerState (ha varias copias) e travamos pente/reserva no maior valor visto para cada arma.
// Layout (igual no 32 e 64 bits, sao ints): ammo[15] = {int tipoMunicao; int reserva} @A ; clip[15] = {int tipoPente; int pente[2]} @A+0x78
// No 32 bits tipoMunicao == tipoPente; no 64 bits sao IDs diferentes (ex.: M4A1 = 24 na reserva e 36 no pente),
// mas os slots ocupados sao os mesmos nas duas tabelas.
class AmmoKeeper
{
    const int N = 15, CLIP = 0x78, SIZE = 0x78 + 15 * 12;
    volatile long[] tables = new long[0];
    readonly Dictionary<string, int[]> max = new Dictionary<string, int[]>(); // tabela/slot -> {tipo, pente0, pente1, reserva}
    volatile bool scanning;
    DateTime lastScan = DateTime.MinValue;
    public int TableCount { get { return tables.Length; } }

    static bool Match(byte[] b, int i)
    {
        if (i + SIZE > b.Length) return false;
        int nz = 0; var seenA = new HashSet<int>(); var seenC = new HashSet<int>();
        for (int k = 0; k < N; k++)
        {
            int ta = BitConverter.ToInt32(b, i + 8 * k), tc = BitConverter.ToInt32(b, i + CLIP + 12 * k);
            if (ta < 0 || ta > 255 || tc < 0 || tc > 255 || (ta == 0) != (tc == 0)) return false; // mesmos slots ocupados
            int cnt = BitConverter.ToInt32(b, i + 8 * k + 4);
            int c0 = BitConverter.ToInt32(b, i + CLIP + 12 * k + 4), c1 = BitConverter.ToInt32(b, i + CLIP + 12 * k + 8);
            if (cnt < 0 || cnt > 9999 || c0 < 0 || c0 > 999 || c1 < 0 || c1 > 999) return false;
            if (ta == 0) { if (cnt != 0 || c0 != 0 || c1 != 0) return false; }
            else
            {
                if (nz != k) return false;                       // slots ocupados ficam no inicio, sem buracos
                if (!seenA.Add(ta) || !seenC.Add(tc)) return false;
                nz++;
            }
        }
        return nz >= 2 && nz <= 12;                              // tabela real tem slots vazios no fim
    }

    // Reprocura as tabelas em segundo plano (troca de fase pode mexer nelas)
    public void MaybeRescan(Game g, bool force)
    {
        if (scanning || (!force && (DateTime.Now - lastScan).TotalSeconds < 5)) return;
        scanning = true; lastScan = DateTime.Now;
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var hits = new HashSet<long>();
                g.ForEachChunkPub(g.ModBase, g.ModEnd, true, SIZE, (b, buf, len) =>
                {
                    for (int i = 0; i + 4 <= len - SIZE; i += 4) if (Match(buf, i)) hits.Add(b + i);
                });
                var arr = new long[hits.Count]; hits.CopyTo(arr);
                tables = arr;
            }
            catch { }
            finally { scanning = false; lastScan = DateTime.Now; }
        });
    }

    public void Reset() { lock (max) max.Clear(); }

    // ---- Vida travada (MW3 64 bits) ----
    // A vida do jogador fica no playerState, 0x2BC bytes antes da tabela de municao (o int anterior, -0x2C0,
    // tambem caiu no teste mas depois virou outro valor, entao nao e usado),
    // em todas as copias do playerState. Descoberto observando a memoria enquanto o jogador levava tiros
    // (150 -> 55 -> 150). O god mode por dvar deixa passar dano quando o script de dificuldade reajusta
    // player_damageMultiplier; aqui a vida volta ao maior valor visto a cada 100ms.
    const int HP = -0x2BC;
    readonly Dictionary<string, int> hpMax = new Dictionary<string, int>();
    public void ResetHealth() { lock (hpMax) hpMax.Clear(); }
    public void ApplyHealth(Game g)
    {
        if (!g.Is64) return;   // offset confirmado so no 64 bits
        var t = tables;
        lock (hpMax)
        foreach (var a in t)
        {
            var b = g.Read(a + HP, 4);
            if (b == null) continue;
            for (int k = 0; k < 1; k++)
            {
                int v = BitConverter.ToInt32(b, 4 * k);
                if (v < 1 || v > 10000) continue;               // fora do esperado (ou morto): nao mexe
                string key = a.ToString("X") + "/" + k;
                int m;
                if (!hpMax.TryGetValue(key, out m) || v > m) { hpMax[key] = v; continue; }
                if (v < m) g.Write(a + HP + 4 * k, BitConverter.GetBytes(m));
            }
        }
    }

    public void Apply(Game g)
    {
        var t = tables;
        lock (max)
        foreach (var a in t)
        {
            var b = g.Read(a, SIZE);
            if (b == null || !Match(b, 0)) continue;
            for (int k = 0; k < N; k++)
            {
                int type = BitConverter.ToInt32(b, 8 * k), ctype = BitConverter.ToInt32(b, CLIP + 12 * k);
                if (type == 0) continue;
                type = type * 1000 + ctype; // identifica a arma pelos dois IDs
                int res = BitConverter.ToInt32(b, 8 * k + 4);
                int c0 = BitConverter.ToInt32(b, CLIP + 12 * k + 4), c1 = BitConverter.ToInt32(b, CLIP + 12 * k + 8);
                string key = a.ToString("X") + "/" + k;
                int[] m;
                if (!max.TryGetValue(key, out m) || m[0] != type) { max[key] = new[] { type, c0, c1, res }; continue; }
                if (c0 > m[1]) m[1] = c0; else if (c0 < m[1]) g.Write(a + CLIP + 12 * k + 4, BitConverter.GetBytes(m[1]));
                if (c1 > m[2]) m[2] = c1; else if (c1 < m[2]) g.Write(a + CLIP + 12 * k + 8, BitConverter.GetBytes(m[2]));
                if (res > m[3]) m[3] = res; else if (res < m[3]) g.Write(a + 8 * k + 4, BitConverter.GetBytes(m[3]));
            }
        }
    }
}

class Feature
{
    public bool IsAmmo;
    public string Label;
    public int VKey;          // tecla de atalho
    public string KeyName;
    public KeyValuePair<string, double>[] Sets; // dvar => valor forcado
    public CheckBox Box;
    public Dictionary<string, byte[]> Originals = new Dictionary<string, byte[]>();

    public Feature(string label, int vkey, string keyName, params object[] pairs)
    {
        Label = label; VKey = vkey; KeyName = keyName;
        Sets = new KeyValuePair<string, double>[pairs.Length / 2];
        for (int i = 0; i < Sets.Length; i++)
            Sets[i] = new KeyValuePair<string, double>((string)pairs[2 * i], Convert.ToDouble(pairs[2 * i + 1]));
    }
}

class TrainerForm : Form
{
    // Cada recurso: dvars forcados enquanto ativo (reescritos a cada 100ms, restaurados ao desativar).
    static readonly Feature[] Features =
    {
        new Feature("Vida infinita (God mode)", 0x74, "F5",
            "player_damageMultiplier", 0, "player_radiusDamageMultiplier", 0, "player_meleeDamageMultiplier", 0,
            "player_deathInvulnerableToMelee", 1, "player_deathInvulnerableToProjectile", 1),
        new Feature("Municao e granadas infinitas", 0x75, "F6") { IsAmmo = true },
        new Feature("Sprint infinito", 0x76, "F7",
            "player_sprintUnlimited", 1),
        new Feature("Sem tranco ao levar tiro", 0x77, "F8",
            "bg_viewKickScale", 0, "bg_viewKickMin", 0, "bg_viewKickMax", 0, "bg_viewKickRandom", 0),
        new Feature("Super pulo", 0x78, "F9",
            "jump_height", 140),
    };

    Label lblStatus = new Label();
    Timer timer = new Timer();
    Game game;
    AmmoKeeper ammo = new AmmoKeeper();
    bool[] prevKeys = new bool[Features.Length];
    int retryTick;

    public TrainerForm()
    {
        Text = "MW3 SP Trainer";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { } // usa o icone embutido no exe
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
        TopMost = true;

        int y = 12;
        foreach (var f in Features)
        {
            var feat = f;
            f.Box = new CheckBox { Text = "[" + f.KeyName + "] " + f.Label };
            f.Box.SetBounds(15, y, 290, 24);
            f.Box.CheckedChanged += (s, e) => Toggle(feat);
            Controls.Add(f.Box);
            y += 28;
        }
        lblStatus.SetBounds(15, y + 6, 290, 50); lblStatus.Text = "Aguardando iw5sp.exe...";
        Controls.Add(lblStatus);
        ClientSize = new Size(320, y + 62);

        timer.Interval = 100;
        timer.Tick += Tick;
        timer.Start();
    }

    void Tick(object s, EventArgs e)
    {
        for (int i = 0; i < Features.Length; i++)
        {
            bool down = (Native.GetAsyncKeyState(Features[i].VKey) & 0x8000) != 0;
            if (down && !prevKeys[i]) Features[i].Box.Checked = !Features[i].Box.Checked;
            prevKeys[i] = down;
        }

        if (game == null || !game.Alive)
        {
            if (game != null) { Native.CloseHandle(game.H); game = null; lblStatus.Text = "Jogo fechado. Aguardando iw5sp.exe..."; }
            if (++retryTick % 20 != 0) return; // tenta a cada ~2s
            Attach();
            return;
        }
        Maintain();
        Apply();
    }

    void Attach()
    {
        var ps = Process.GetProcessesByName("iw5sp");
        if (ps.Length == 0) return;
        var p = ps[0];
        if ((DateTime.Now - p.StartTime).TotalSeconds < 8) { lblStatus.Text = "Jogo iniciando..."; return; }
        var h = Native.OpenProcess(0x0010 | 0x0020 | 0x0008 | 0x0400, false, p.Id);
        if (h == IntPtr.Zero) { lblStatus.Text = "Falha ao abrir processo. Execute como administrador."; return; }
        var g = new Game { Proc = p, H = h };
        if (!g.Init("iw5sp.exe"))
        {
            Native.CloseHandle(h);
            lblStatus.Text = "Nao consegui ler o modulo do jogo (aguarde ou execute como administrador).";
            return;
        }
        lblStatus.Text = "Procurando enderecos (" + (g.Is64 ? "64" : "32") + " bits)..."; Refresh();
        var names = new HashSet<string>();
        foreach (var f in Features) foreach (var kv in f.Sets) names.Add(kv.Key);
        string err;
        try { err = g.Resolve(names); g.FindBakedConstants(BakedDvars); g.FindFallPatches(); }
        catch (Exception ex) { err = ex.Message; }
        game = g; ammo = new AmmoKeeper(); allNames = names;
        UpdateStatus();
        foreach (var f in Features) if (f.Box.Checked) SaveOriginals(f);
    }

    HashSet<string> allNames = new HashSet<string>();
    // dvars que podem ter virado constante no codigo na versao 64 bits
    static readonly string[] BakedDvars = { "jump_height" };
    volatile bool rescanning;
    Dictionary<string, Dvar> rescanResult;
    int rescanTick;

    void UpdateStatus()
    {
        int found = game.Dvars.Count, total = allNames.Count;
        lblStatus.Text = "Conectado ao iw5sp.exe " + (game.Is64 ? "64" : "32") + " bits (" + found + "/" + total + " dvars)." +
            (found < total ? "\nAlguns dvars so aparecem dentro de uma missao; continuo procurando..." : "");
    }

    // A cada ~3s: descarta dvars que sairam do lugar e procura (em segundo plano) os que faltam.
    // Algumas versoes do iw5sp.exe so registram os dvars do jogador ao carregar uma missao.
    void Maintain()
    {
        if (rescanResult != null)
        {
            foreach (var kv in rescanResult) if (!game.Dvars.ContainsKey(kv.Key)) game.Dvars[kv.Key] = kv.Value;
            rescanResult = null;
            UpdateStatus();
        }
        if (++rescanTick % 30 != 0) return;
        var gone = new List<string>();
        foreach (var d in game.Dvars.Values) if (!game.StillValid(d)) gone.Add(d.Name);
        foreach (var n in gone) { game.Dvars.Remove(n); foreach (var f in Features) f.Originals.Remove(n); }
        if (gone.Count > 0) UpdateStatus();
        if (rescanning || game.Dvars.Count >= allNames.Count) return;
        var missing = new List<string>();
        foreach (var n in allNames) if (!game.Dvars.ContainsKey(n)) missing.Add(n);
        var g = game;
        rescanning = true;
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var r = g.FindInModule(missing);
                var tmp = new Game { Proc = g.Proc, H = g.H, Is64 = g.Is64, ModBase = g.ModBase, ModEnd = g.ModEnd, Dvars = r };
                tmp.FindBakedConstants(BakedDvars);
                if (r.Count > 0) rescanResult = r;
            }
            catch { }
            finally { rescanning = false; }
        });
    }

    IEnumerable<KeyValuePair<Dvar, double>> Targets(Feature f)
    {
        foreach (var kv in f.Sets) { Dvar d; if (game.Dvars.TryGetValue(kv.Key, out d)) yield return new KeyValuePair<Dvar, double>(d, kv.Value); }
    }

    void SaveOriginals(Feature f)
    {
        f.Originals.Clear();
        foreach (var t in Targets(f)) f.Originals[t.Key.Name] = game.Read(t.Key.ValueAddr, game.Size(t.Key));
    }

    void Restore(Feature f)
    {
        foreach (var t in Targets(f))
        {
            byte[] o;
            if (f.Originals.TryGetValue(t.Key.Name, out o) && o != null) game.WriteValue(t.Key, o);
        }
    }

    // Bip agudo subindo = ativado, grave descendo = desativado (em thread separada p/ nao travar)
    static void PlayBeep(bool on)
    {
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (on) { Console.Beep(900, 70); Console.Beep(1300, 90); }
                else { Console.Beep(700, 70); Console.Beep(450, 90); }
            }
            catch { }
        });
    }

    void Toggle(Feature f)
    {
        PlayBeep(f.Box.Checked);
        if (f.IsAmmo) { ammo.Reset(); if (f.Box.Checked && game != null && game.Alive) ammo.MaybeRescan(game, true); }
        if (f.KeyName == "F5") { ammo.ResetHealth(); if (f.Box.Checked && game != null && game.Alive) ammo.MaybeRescan(game, true); }
        if (game == null || !game.Alive) return;
        if (f.Box.Checked) SaveOriginals(f); else Restore(f);
    }

    void Apply()
    {
        bool noFall = false;
        foreach (var f in Features) if (f.Box.Checked && (f.KeyName == "F5" || f.KeyName == "F9")) noFall = true;
        game.SetNoFallDamage(noFall);
        foreach (var f in Features)
        {
            if (f.IsAmmo && f.Box.Checked) { ammo.MaybeRescan(game, false); ammo.Apply(game); }
            if (f.KeyName == "F5" && f.Box.Checked && game.Is64) { ammo.MaybeRescan(game, false); ammo.ApplyHealth(game); }
        }
        // Reescreve a cada 100ms porque scripts do jogo podem reajustar esses valores.
        foreach (var f in Features)
            if (f.Box.Checked)
                foreach (var t in Targets(f))
                {
                    if (!f.Originals.ContainsKey(t.Key.Name)) f.Originals[t.Key.Name] = game.Read(t.Key.ValueAddr, game.Size(t.Key));
                    game.WriteValue(t.Key, game.Encode(t.Key, t.Value));
                }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (game != null && game.Alive) { foreach (var f in Features) if (f.Box.Checked) Restore(f); game.SetNoFallDamage(false); }
        base.OnFormClosing(e);
    }

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.Run(new TrainerForm());
    }
}
