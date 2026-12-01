using System.Buffers.Binary;
using System.Security.Cryptography;
using Wasmtime;

namespace VelaShell.Identity.Captcha;

/// <summary>
/// HashWX 工作量证明的服务端校验。
///
/// 哈希本身不在这里重写:直接在进程里跑 <c>wwwroot/lib/cap/hashwx.wasm</c> ——
/// 浏览器端求解用的就是这同一个文件(它与 capjs-core 自带的那份逐字节相同),
/// 于是"服务端认的"与"浏览器算的"不可能出现一位之差。
/// 这个模块没有任何导入,跑在 Wasmtime 的沙箱里,碰不到宿主的文件、网络与内存。
///
/// 校验一个解只要算一次哈希(求解要算几十万次),所以一个实例加一把锁就够了。
/// 逻辑与 capjs-core 0.1.20 的 <c>verifyHashwxSolution</c> 一一对应。
/// </summary>
public sealed class HashWx(IWebHostEnvironment environment) : IDisposable
{
    /// <summary>质询字节数。</summary>
    public const int ChallengeSize = 32;

    /// <summary>单个子质询的难度上限(与验证组件一致)。</summary>
    public const int MaxDifficulty = 1_000_000_000;

    /// <summary>每个生成的哈希函数覆盖的 nonce 数。</summary>
    public const int NoncesPerHash = 65_536;

    /// <summary>wasm 在站点里的位置。浏览器从这里下载,服务端从这里加载。</summary>
    public const string WasmPath = "lib/cap/hashwx.wasm";

    private const int SeedSize = 32;

    // 0 = 解释执行。服务端每次只算一个哈希,用不着 JIT 编译生成的程序。
    private const int Interpreted = 0;

    private readonly Lock _gate = new();
    private Runtime? _runtime;

    /// <summary>
    /// 校验一个解:<c>hash(seed(challenge, nonce / n), nonce) ≤ u64::MAX / d</c>。
    /// </summary>
    public bool Verify(ReadOnlySpan<byte> challenge, int difficulty, int noncesPerHash, ulong nonce)
    {
        if (challenge.Length != ChallengeSize || difficulty is < 1 or > MaxDifficulty || noncesPerHash < 1)
        {
            return false;
        }

        Span<byte> input = stackalloc byte[ChallengeSize + 8];
        challenge.CopyTo(input);
        BinaryPrimitives.WriteUInt64LittleEndian(input[ChallengeSize..], nonce / (ulong)noncesPerHash);
        Span<byte> seed = stackalloc byte[SeedSize];
        SHA256.HashData(input, seed);

        return Hash(seed, nonce) <= ulong.MaxValue / (ulong)difficulty;
    }

    /// <summary>提前加载并试算一次。启动时调用,模块坏了在日志里早早看到,而不是等第一个人登录。</summary>
    public void Warmup() => _ = Hash(new byte[SeedSize], 0);

    private ulong Hash(ReadOnlySpan<byte> seed, ulong nonce)
    {
        lock (_gate)
        {
            Runtime runtime = _runtime ??= Runtime.Load(environment);
            seed.CopyTo(runtime.Memory.GetSpan(runtime.SeedPointer, SeedSize));
            runtime.Make(runtime.Context, runtime.SeedPointer);
            return unchecked((ulong)runtime.Exec(runtime.Context, unchecked((long)nonce)));
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _runtime?.Dispose();
            _runtime = null;
        }
    }

    private sealed class Runtime : IDisposable
    {
        private readonly Engine _engine;
        private readonly Module _module;
        private readonly Store _store;

        private Runtime(Engine engine, Module module, Store store, Instance instance)
        {
            _engine = engine;
            _module = module;
            _store = store;
            Memory = instance.GetMemory("memory") ?? throw Missing("memory");
            Make = instance.GetAction<int, int>("hashwx_make") ?? throw Missing("hashwx_make");
            Exec = instance.GetFunction<int, long, long>("hashwx_exec") ?? throw Missing("hashwx_exec");
            instance.GetAction("_initialize")?.Invoke();

            int context = (instance.GetFunction<int, int>("hashwx_alloc") ?? throw Missing("hashwx_alloc"))(Interpreted);
            if (context <= 0)
            {
                throw new InvalidOperationException("hashwx_alloc 失败。");
            }
            Context = context;
            SeedPointer = (instance.GetFunction<int, int>("hashwx_seed") ?? throw Missing("hashwx_seed"))(context);
        }

        public Memory Memory { get; }
        public Action<int, int> Make { get; }
        public Func<int, long, long> Exec { get; }
        public int Context { get; }
        public int SeedPointer { get; }

        public static Runtime Load(IWebHostEnvironment environment)
        {
            Microsoft.Extensions.FileProviders.IFileInfo file = environment.WebRootFileProvider.GetFileInfo(WasmPath);
            if (!file.Exists)
            {
                throw new FileNotFoundException($"找不到 wwwroot/{WasmPath},人机验证无法校验。");
            }
            using Stream stream = file.CreateReadStream();
            Engine engine = new();
            Module module = Module.FromStream(engine, "hashwx", stream);
            Store store = new(engine);
            using Linker linker = new(engine);
            return new(engine, module, store, linker.Instantiate(store, module));
        }

        public void Dispose()
        {
            _store.Dispose();
            _module.Dispose();
            _engine.Dispose();
        }

        private static InvalidOperationException Missing(string name) =>
            new($"hashwx.wasm 缺少导出 {name},与本服务对接的版本不一致。");
    }
}
