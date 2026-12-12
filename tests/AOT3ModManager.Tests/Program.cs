// Self-contained test runner (no NuGet needed). Run: dotnet run --project tests/AOT3ModManager.Tests
// Builds a fake game folder with the same layout as Attack on Titan 3 and checks that every
// operation, including crashes in the middle of a step, leaves the game byte-for-byte vanilla
// once mods are removed.
using AOT3ModManager.Core;

var t = new Runner();
t.Run("mapper: real mod shapes go to the right place", Tests.Mapper);
t.Run("mapper: unsafe paths are refused", Tests.UnsafePaths);
t.Run("install: archive layout -> mods/<id>/files/<game path>", Tests.Install);
t.Run("apply then untick all = byte-identical vanilla", Tests.ApplyAndRestore);
t.Run("apply twice changes nothing the second time", Tests.Idempotent);
t.Run("conflict: top of the list wins, reorder swaps it", Tests.Conflicts);
t.Run("file changed outside the manager is not clobbered", Tests.ExternalChange);
t.Run("crash at every step of deploy/undeploy recovers to a clean state", Tests.CrashEverywhere);
t.Run("Mod Loader present: normal dinput8.dll mods run side by side as <mod>.asi", Tests.ModLoader);
t.Run("Python __pycache__ folders go with their mod", Tests.PythonCaches);
t.Run("the Mod Loader download is found in Downloads", Tests.FindModLoaderZip);
t.Run("mod settings: gear finds the .ini, edits in place, edits are kept", Tests.ModSettings);
t.Run("built-in Mod Loader: lives in _system, goes in with the mods, adopted when dropped", Tests.BuiltInModLoader);
t.Run("requirements: AI Companions needs Mod Loader + Menu Creation", Tests.Requires);
t.Run("Mod Loader status.json is matched to mods", Tests.LoaderStatus);
t.Run("player_editable files are copied and the player's edits kept", Tests.PlayerEditable);
t.Run("folders created for mods are removed; foreign files reported", Tests.CreatedDirs);
t.Run("read-only originals are handled", Tests.ReadOnly);
t.Run("verify: quick, and full against the built-in list of original files", Tests.Verify);
t.Run("copy mode (no hard links) behaves the same", Tests.CopyMode);
t.Run("download names are cleaned", Tests.Names);
t.Run("full app flow: auto-detect, install zip + folder, tick, apply, restore", Tests.AppFlow);
t.Run("variants: V1/V2 kept, switching redeploys", Tests.Variants);
t.Run("mods with their own installer are never copied into the game", Tests.InstallerMod);
t.Run("3,000-file mod: fast apply, crash mid-undeploy recovers", Tests.BigMod);
t.Run("Mod Loader present: version.dll ASI loader skipped", Tests.ModLoaderSkipsAsiLoader);
t.Run("Nexus info: real names, file-based update check, user edits kept", Tests.NexusInfo);
t.Run("installing a newer download updates the mod in place", Tests.UpdateInPlace);
if (Environment.GetEnvironmentVariable("AOT3_REAL_INDEX") is { } realIndex && Environment.GetEnvironmentVariable("AOT3_REAL_MODS") is { } realMods)
    t.Run("REAL: your downloaded mods against your real game file list", () => Tests.RealMods(realIndex, realMods));
return t.Finish();

sealed class Runner
{
    int _pass, _fail;
    public void Run(string name, Action test)
    {
        try { test(); _pass++; Console.WriteLine($"PASS  {name}"); }
        catch (Exception e) { _fail++; Console.WriteLine($"FAIL  {name}\n      {e.GetType().Name}: {e.Message}\n{e.StackTrace}"); }
    }
    public int Finish()
    {
        Console.WriteLine($"\n{_pass} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }
}

static class Assert
{
    public static void True(bool c, string msg) { if (!c) throw new Exception(msg); }
    public static void Eq<T>(T a, T b, string msg) { if (!EqualityComparer<T>.Default.Equals(a, b)) throw new Exception($"{msg}: expected '{b}', got '{a}'"); }
}

sealed class Sandbox : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "aot3mm-test-" + Guid.NewGuid().ToString("N")[..8]);
    public string Game => Path.Combine(Dir, "Attack on Titan 3");
    public string Manager => Path.Combine(Game, "MOD MANAGER");
    public string Mods => Path.Combine(Manager, "mods");
    public string State => Path.Combine(Manager, "_state");
    public string Downloads => Path.Combine(Dir, "downloads");

    public static readonly Dictionary<string, int> GameFiles = new()
    {
        ["AOT3.exe"] = 5000,
        ["steam_api64.dll"] = 800,
        ["sl.interposer.dll"] = 300,
        ["asset/mr/PM05_00.webm"] = 9000,
        ["asset/mr/PM99_99.webm"] = 8000,
        ["asset/mr/PM01_00.webm"] = 7000,
        ["asset/fdata/release/root.rdb"] = 4000,
        ["asset/fdata/release/root.rdx"] = 160,
        ["asset/fdata/release/0x00032020.fdata"] = 20000,
        ["asset/fdata/release/data/0a/0xd44aa40a.file"] = 6000,
        ["asset/fdata/release/data/88/0x604bda88.file"] = 1192,
    };

    public Sandbox()
    {
        foreach (var (rel, size) in GameFiles) Write(Game, rel, size, rel);
        Directory.CreateDirectory(Mods);
    }

    /// <summary>The sandbox game's original files in the same "md5 size path" form as the manager's built-in list (exe and Steam API left out, like there).</summary>
    public List<GameFile> OriginalList() => VanillaVerifier.ParseList(string.Join("\n",
        GameFiles.Keys.Where(k => k.StartsWith("asset/") || k.StartsWith("sl.")).Select(k =>
            $"{FileOps.Md5(Path.Combine(Game, k))} {new FileInfo(Path.Combine(Game, k)).Length} {k}")));

    public static void Write(string root, string rel, int size, string seed)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        var rnd = new Random(seed.GetHashCode());
        var b = new byte[size];
        rnd.NextBytes(b);
        File.WriteAllBytes(p, b);
    }

    public GameIndex Index() => GameIndex.Scan(Game, [Manager]);
    public StateStore Store() => new(State);
    public ModRepository Repo() => new(Mods, Path.Combine(Manager, "mods.json"));
    public Deployer Deployer(bool hardLinks = true) => new(Game, Store()) { UseHardLinks = hardLinks };

    /// <summary>Every file (with MD5) and every folder of the game, without the manager's own folder.</summary>
    public string Snapshot()
    {
        var idx = GameIndex.Scan(Game, [Manager]);
        var files = idx.Files.OrderBy(x => x, StringComparer.Ordinal).Select(f => f + "=" + FileOps.Md5(Path.Combine(Game, f)));
        var dirs = idx.Dirs.OrderBy(x => x, StringComparer.Ordinal).Select(d => d + "/");
        return string.Join("\n", files.Concat(dirs));
    }

    /// <summary>Creates an "extracted download" folder with the given files and installs it.</summary>
    public Mod InstallMod(string name, params (string path, int size)[] files)
    {
        var src = Path.Combine(Downloads, name + "-" + Guid.NewGuid().ToString("N")[..6]);
        foreach (var (p, s) in files) Write(src, p, s, name + p);
        return Repo().Install(src, name, name + ".zip", Index());
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Dir, true);
        }
        catch { }
    }
}

static class Tests
{
    public static void Mapper()
    {
        using var s = new Sandbox();
        var idx = s.Index();

        // Mod 31 from Nexus: one webm inside a "mod" folder
        var r = ModMapper.Map(["mod/PM05_00.webm"], idx);
        Assert.Eq(r.Map.Keys.Single(), "asset/mr/PM05_00.webm", "Mod 31 target");

        // Stutter Reduction: a lone dinput8.dll
        r = ModMapper.Map(["dinput8.dll"], idx);
        Assert.Eq(r.Map.Keys.Single(), "dinput8.dll", "Stutter target");

        // Opening replacement: hashed .file + readme
        r = ModMapper.Map(["Opening/0xd44aa40a.file", "Opening/README.txt"], idx);
        Assert.Eq(r.Map.Keys.Single(), "asset/fdata/release/data/0a/0xd44aa40a.file", "hashed .file target");
        Assert.Eq(r.Docs.Single(), "Opening/README.txt", "readme is a doc");

        // Full game path inside a wrapper
        r = ModMapper.Map(["MyMod v2/asset/mr/PM01_00.webm"], idx);
        Assert.Eq(r.Map.Keys.Single(), "asset/mr/PM01_00.webm", "asset path kept");

        // Titan Shift style: dll + sidecar folder next to the exe
        r = ModMapper.Map(["dinput8.dll", "TitanShift/config.json", "TitanShift/anims/a.bin"], idx);
        Assert.True(r.Map.ContainsKey("TitanShift/anims/a.bin") && r.Map.ContainsKey("TitanShift/config.json"), "sidecar folder next to exe");

        // Mod Loader style
        r = ModMapper.Map(["dinput8.dll", "plugins/aot3_hook.dll", "plugins/python/x.pyd"], idx);
        Assert.Eq(r.Map.Count, 3, "loader files");

        // Nexus #14 Menu Creation: only aot3mods\... (no dll at the top), must not be taken for a wrapper folder
        r = ModMapper.Map(["aot3mods/mods/aot3-menu/aot3_menu.py", "aot3mods/mods/aot3-menu/files.json", "aot3mods/downloads/aot3-menu/README.txt"], idx);
        Assert.True(r.Map.ContainsKey("aot3mods/mods/aot3-menu/aot3_menu.py") && r.Unmapped.Count == 0, "aot3mods kept beside the exe");

        // Unknown file: never guessed
        r = ModMapper.Map(["stuff/mystery.bin"], idx);
        Assert.Eq(r.Unmapped.Single(), "stuff/mystery.bin", "unknown stays unmapped");

        // Variants V1/V2 for the same target: first kept, warning given
        r = ModMapper.Map(["V1/PM99_99.webm", "V2/PM99_99.webm"], idx);
        Assert.Eq(r.Map.Count, 1, "one variant kept");
        Assert.True(r.Warnings.Any(w => w.Contains("versions")), "variant warning");
        Assert.Eq(r.Variants["asset/mr/PM99_99.webm"].Single(), "V2/PM99_99.webm", "other variant remembered");

        // Nexus #25: variant tag in the name + a hashed .file, all at the archive root
        r = ModMapper.Map(["0xd44aa40a.file", "PM99_99 _V1.webm", "PM99_99 _V2.webm"], idx);
        Assert.Eq(r.Map["asset/mr/PM99_99.webm"], "PM99_99 _V1.webm", "V1 used by default");
        Assert.Eq(r.Variants["asset/mr/PM99_99.webm"].Single(), "PM99_99 _V2.webm", "V2 kept as variant");
        Assert.True(r.Map.ContainsKey("asset/fdata/release/data/0a/0xd44aa40a.file"), "hashed .file");

        // Nexus #16 Anime Names: replaces data4.arc, adds a new .arc
        idx = GameIndex.FromList(s.Game, Sandbox.GameFiles.Keys.Append("asset/archive/data4.arc"));
        r = ModMapper.Map(["data4.arc", "z_AnimeNames.arc"], idx);
        Assert.True(r.Map.ContainsKey("asset/archive/data4.arc") && r.Map.ContainsKey("asset/archive/z_AnimeNames.arc"), "new .arc goes to asset/archive");

        // Nexus #5 THAIMOD: full paths incl. a language folder, new fdata, root.rdb, dinput8
        r = ModMapper.Map(["asset/fdata/release/root.rdb", "asset/fdata/release/itIT/0xd4e2f726.fdata", "asset/fdata/release/0xffe00001.fdata", "dinput8.dll", "README.txt"], idx);
        Assert.Eq(r.Map.Count, 4, "THAIMOD files");
        Assert.True(r.Map.ContainsKey("asset/fdata/release/itIT/0xd4e2f726.fdata"), "language folder kept");

        // Nexus #4 No-Intro: ASI loader + scripts
        r = ModMapper.Map(["version.dll", "scripts/AOT3-No-Intro.asi", "scripts/AOT3-No-Intro.ini", "ReadMe.txt"], idx);
        Assert.Eq(r.Map.Count, 3, "No-Intro files");

        // Patchers and tools are never copied into the game (#9 Infinite Gas, #35 BPS, #2 save tool)
        foreach (var files in new[] { new[] { "AOT3 Gas Infinito.ps1", "Instalar.cmd", "gas.json" }, ["PLUS500.bps", "README.txt"], ["Tool/AOT3PresetTool.exe", "Tool/README.txt"] })
        {
            r = ModMapper.Map(files, idx);
            Assert.True(r.Installer != null && r.Map.Count == 0, "installer detected: " + files[0]);
        }

        // ...but programs the Mod Loader runs are normal files (#13 Python runtime, #26 C source)
        r = ModMapper.Map(["dinput8.dll", "plugins/aot3_hook.dll", "aot3mods/runtime/python/python.exe"], idx);
        Assert.True(r.Installer == null && r.Map.Count == 3, "Mod Loader is not an installer");
        r = ModMapper.Map(["dinput8.dll", "source/BUILD.txt", "source/x.c"], idx);
        Assert.True(r.Installer == null && r.Map.Count == 1, "C source is docs, not an installer");
    }

    public static void Variants()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var mod = s.InstallMod("Opening", ("PM99_99 _V1.webm", 100), ("PM99_99 _V2.webm", 100));
        Assert.Eq(mod.Meta.Variants!["asset/mr/PM99_99.webm"].Current, "PM99_99 _V1.webm", "V1 first");
        var v1 = File.ReadAllBytes(mod.Files["asset/mr/PM99_99.webm"]);

        var d = s.Deployer();
        Assert.True(d.Apply([mod]).Success, "apply V1");
        ModRepository.ChooseVariant(mod, "asset/mr/PM99_99.webm", "PM99_99 _V2.webm");
        mod = s.Repo().LoadAll(s.Index()).Single();
        var rep = d.Apply([mod]);
        Assert.True(rep.Success && rep.Deployed == 1 && rep.Removed == 1, "switching a variant redeploys the file (same size!)");
        var inGame = File.ReadAllBytes(Path.Combine(s.Game, "asset/mr/PM99_99.webm"));
        Assert.True(!inGame.SequenceEqual(v1), "game now has V2");
        Assert.True(File.Exists(Path.Combine(mod.Folder, "variants", "PM99_99 _V1.webm")), "V1 parked in variants/");
        d.Apply([]);
        Assert.Eq(s.Snapshot(), vanilla, "vanilla");
    }

    public static void InstallerMod()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var mod = s.InstallMod("Infinite Gas", ("Instalar.cmd", 10), ("gas.ps1", 10), ("Leia-me.txt", 10));
        Assert.True(mod.IsInstaller && mod.Files.Count == 0, "installer mod deploys nothing");
        Assert.True(File.Exists(Path.Combine(mod.Folder, "tool", "Instalar.cmd")), "kept in tool/ for the user");
        mod = s.Repo().LoadAll(s.Index()).Single();
        Assert.True(mod.IsInstaller && mod.Warnings.Any(w => w.Contains("own installer")), "still flagged after reload");
        Assert.True(s.Deployer().Apply([mod]).Success, "apply is a no-op");
        Assert.Eq(s.Snapshot(), vanilla, "game untouched");
    }

    public static void BigMod()
    {
        // Mod Loader ships ~3,800 files (a whole Python runtime). Apply must stay fast and crash-safe.
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var files = Enumerable.Range(0, 3000).Select(i => ($"aot3mods/runtime/python/Lib/m{i / 100}/f{i}.py", 20)).ToList();
        files.Add(("dinput8.dll", 900));
        files.Add(("plugins/aot3_hook.dll", 100));
        var loader = s.InstallMod("Mod Loader", files.ToArray());
        Assert.True(loader.IsModLoader, "loader detected");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var d = s.Deployer();
        Assert.True(d.Apply([loader]).Success, "apply 3002 files");
        Console.WriteLine($"      (apply of {loader.Files.Count} files: {sw.Elapsed.TotalSeconds:0.0}s)");
        Assert.True(sw.Elapsed.TotalSeconds < 60, "apply is fast");

        // crash half-way through removing it, between two manifest saves
        var crash = s.Deployer();
        var n = 0;
        crash.Fault = name => { if (name == "undeploy:manifest" && ++n == 1234) throw new ProcessDied(); };
        try { CrashingApply(crash, []); } catch (ProcessDied) { }
        var rep = s.Deployer().Apply([]);
        Assert.True(rep.Success && rep.RecoveredFromCrash, "recovered");
        Assert.Eq(s.Snapshot(), vanilla, "vanilla after crash in a 3000-file undeploy");
        Assert.Eq(s.Store().LoadManifest().Entries.Count, 0, "manifest empty");
    }

    public static void UpdateInPlace()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var ctx = new ManagerContext(s.Manager);
        var ex = new IArchiveExtractor[] { new ZipExtractor() };
        string Zip(string name, params (string path, int size)[] files)
        {
            var src = Path.Combine(s.Downloads, "src-" + Guid.NewGuid().ToString("N")[..6]);
            foreach (var (p, size) in files) Sandbox.Write(src, p, size, name + p);
            var zip = Path.Combine(s.Downloads, name);
            System.IO.Compression.ZipFile.CreateFromDirectory(src, zip);
            return zip;
        }

        var other = ctx.Install(Zip("Mod 31 1 2026-12-11T22-07Z zkn0IhQ2k.zip", ("mod/PM05_00.webm", 300)), ex);
        var v110 = ctx.Install(Zip("Titan Shift 24 1.1.0 2026-12-11T10-00Z aaaaaaaaa.zip", ("dinput8.dll", 500), ("TitanShift/pace.bin", 10)), ex);
        // order: Titan Shift on top, Mod 31 below; only Titan Shift ticked
        ctx.SaveList([(v110.Id, true), (other.Id, false)]);
        Assert.True(ctx.CreateDeployer().Apply(ctx.LoadMods().Where(m => ctx.EnabledIds().Contains(m.Id)).ToList()).Success, "apply v1.1.0");

        var v111 = ctx.Install(Zip("Titan Shift 24 1.1.1 2026-12-11T22-04Z lFVMtcLPf.zip", ("dinput8.dll", 600)), ex);
        Assert.Eq(v111.Id, v110.Id, "same mod folder");
        Assert.Eq(v111.UpdatedFrom, "1.1.0", "recognised as an update");
        Assert.Eq(v111.Meta.Version, "1.1.1", "new version");
        var list = ctx.Repo.LoadList();
        Assert.Eq(string.Join(",", list.Order), $"{v110.Id},{other.Id}", "place in the list kept");
        Assert.True(ctx.EnabledIds().Contains(v110.Id) && !ctx.EnabledIds().Contains(other.Id), "ticks kept");
        Assert.Eq(new FileInfo(Path.Combine(s.Game, "dinput8.dll")).Length, 500L, "game still has the old version until Apply");

        var enabled = ctx.LoadMods().Where(m => ctx.EnabledIds().Contains(m.Id)).ToList();
        Assert.True(ctx.HasPendingChanges(enabled), "update shows as pending");
        Assert.True(ctx.CreateDeployer().Apply(enabled).Success, "apply v1.1.1");
        Assert.Eq(new FileInfo(Path.Combine(s.Game, "dinput8.dll")).Length, 600L, "new version in the game");
        Assert.True(!File.Exists(Path.Combine(s.Game, "TitanShift", "pace.bin")), "file dropped by the new version is removed");

        // A different file of the same Nexus mod (the .asi variant) is a separate mod, not an update
        var asi = ctx.Install(Zip("Titan Shift (for Mod Loader - .asi) 24 1.1.1 2026-12-11T22-04Z bbbbbbbbb.zip", ("plugins/TitanShift.asi", 50)), ex);
        Assert.True(asi.UpdatedFrom == null && asi.Id != v110.Id, "other file of the same mod is its own entry");

        // Died between the two folder moves of an update: the old version comes back
        Directory.Move(other.Folder, Path.Combine(s.Mods, "_replacing_" + other.Id));
        Assert.True(ctx.LoadMods().Any(m => m.Id == other.Id), "half-done update recovered");

        Assert.True(ctx.CreateDeployer().Apply([]).Success, "restore");
        Assert.Eq(s.Snapshot(), vanilla, "vanilla");
    }

    public static void NexusInfo()
    {
        // Shape of a real answer from api.nexusmods.com/v2/graphql (December 2026)
        const string json = """
        {"data":{"info":{"nodes":[
          {"modId":31,"name":"Youseebiggirl OST Reiner y Bertholdt revelacion","summary":"Youseebiggirl OST","author":"FabriMARTUY","version":"3"},
          {"modId":24,"name":"Titan Shift - Play as the Shifters","summary":"Become a Titan shifter.","author":"vantastepping","version":"1.1.1"}]},
         "f31":[{"name":"Mod","version":"1","category":"MAIN","date":1797026866}],
         "f24":[{"name":"Titan Shift","version":"1.1.0","category":"OLD_VERSION","date":1797019303},
                {"name":"Titan Shift","version":"1.1.1","category":"MAIN","date":1797026645},
                {"name":"Titan Shift (for Mod Loader - .asi)","version":"1.1.1","category":"OPTIONAL","date":1797026669}]}}
        """;
        var info = NexusClient.Parse(json);
        Assert.Eq(info.Count, 2, "two mods parsed");
        Assert.Eq(info[24].Files.Count, 3, "files parsed");
        Assert.True(NexusClient.BuildQuery([24, 31]).Contains("f24: modFiles(modId: 24, gameId: 11367)"), "query asks for files");

        Mod M(string source, string? version) => new()
        {
            Id = "x", Folder = Path.GetTempPath(),
            Meta = new ModMeta { Name = "Mod 31", Source = source, Version = version, NexusId = 0 },
        };

        // Page says v3 but the file "Mod" is v1: no false update; real name and author filled in
        var m31 = M("Mod 31 1 2026-12-11T22-07Z zkn0IhQ2k.rar", "1");
        Assert.True(NexusClient.ApplyTo(m31, info[31], DateTime.UtcNow), "changed");
        Assert.Eq(m31.Meta.Name, "Youseebiggirl OST Reiner y Bertholdt revelacion", "real name");
        Assert.Eq(m31.Meta.Author, "FabriMARTUY", "author");
        Assert.Eq(m31.Meta.NexusUpdate, null, "page version is not a file update");

        // Same file, newer version on Nexus -> update; current version -> none
        var old = M("Titan Shift 24 1.1.0 2026-12-11T10-00Z aaaaaaaaa.zip", "1.1.0");
        NexusClient.ApplyTo(old, info[24], DateTime.UtcNow);
        Assert.Eq(old.Meta.NexusUpdate, "1.1.1", "update found");
        var current = M("Titan Shift 24 1.1.1 2026-12-11T22-04Z lFVMtcLPf.zip", "1.1.1");
        NexusClient.ApplyTo(current, info[24], DateTime.UtcNow);
        Assert.Eq(current.Meta.NexusUpdate, null, "up to date");

        // Names the user typed are kept
        var edited = M("Titan Shift 24 1.1.1 2026-12-11T22-04Z lFVMtcLPf.zip", "1.1.1");
        edited.Meta.Name = "My Titans";
        edited.Meta.UserEdited = true;
        NexusClient.ApplyTo(edited, info[24], DateTime.UtcNow);
        Assert.Eq(edited.Meta.Name, "My Titans", "user edit kept");
    }

    public static void ModLoaderSkipsAsiLoader()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var loader = s.InstallMod("Mod Loader", ("dinput8.dll", 900), ("plugins/aot3_hook.dll", 100));
        var noIntro = s.InstallMod("No-Intro", ("version.dll", 300), ("scripts/AOT3-No-Intro.asi", 50));
        var rep = s.Deployer().Apply([loader, noIntro]);
        Assert.True(rep.Success, "apply");
        Assert.True(!File.Exists(Path.Combine(s.Game, "version.dll")), "version.dll skipped with Mod Loader");
        Assert.True(File.Exists(Path.Combine(s.Game, "scripts", "AOT3-No-Intro.asi")), ".asi still installed");
        rep = s.Deployer().Apply([noIntro]);
        Assert.True(File.Exists(Path.Combine(s.Game, "version.dll")), "version.dll used without Mod Loader");
        s.Deployer().Apply([]);
        Assert.Eq(s.Snapshot(), vanilla, "vanilla");
    }

    public static void UnsafePaths()
    {
        foreach (var bad in new[] { "../evil.dll", "a/../../evil.dll", "C:/Windows/x.dll", "a/./../b", "..\\..\\x.dll" })
        {
            var threw = false;
            try { RelPath.ToFull("/tmp/game", bad); } catch (InvalidDataException) { threw = true; }
            Assert.True(threw, "should refuse " + bad);
        }
        Assert.Eq(RelPath.Normalize("asset\\mr\\X.webm"), "asset/mr/X.webm", "backslashes");
        // a leading slash inside an archive is treated as relative and stays inside the game folder
        var gameRoot = Path.GetFullPath("/tmp/game") + Path.DirectorySeparatorChar;
        Assert.True(RelPath.ToFull("/tmp/game", "/etc/passwd").StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase), "leading slash stays inside");
    }

    public static void Install()
    {
        using var s = new Sandbox();
        var mod = s.InstallMod("Mod 31", ("mod/PM05_00.webm", 3000), ("mod/readme.txt", 10));
        Assert.True(File.Exists(Path.Combine(s.Mods, "Mod 31", "files", "asset", "mr", "PM05_00.webm")), "file under files/<game path>");
        Assert.True(File.Exists(Path.Combine(s.Mods, "Mod 31", "docs", "mod", "readme.txt")), "doc kept");
        Assert.True(File.Exists(Path.Combine(s.Mods, "Mod 31", "mod.json")), "mod.json written");
        Assert.Eq(mod.Files.Count, 1, "one deployable file");

        var again = s.InstallMod("Mod 31", ("mod/PM05_00.webm", 3000));
        Assert.Eq(again.Id, "Mod 31 (2)", "second install gets a new id");

        var all = s.Repo().LoadAll(s.Index());
        Assert.Eq(all.Count, 2, "both mods load back");
        Assert.Eq(all[0].Id, "Mod 31 (2)", "newest install is on top");
    }

    public static void ApplyAndRestore()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var m31 = s.InstallMod("Mod 31", ("mod/PM05_00.webm", 3000));
        var stutter = s.InstallMod("Stutter", ("dinput8.dll", 500));
        var deep = s.InstallMod("Deep", ("asset/new/folder/x.bin", 50), ("0xd44aa40a.file", 77));

        var d = s.Deployer();
        var rep = d.Apply([m31, stutter, deep]);
        Assert.True(rep.Success, string.Join(";", rep.Errors));
        Assert.Eq(rep.Deployed, 4, "deployed");
        Assert.True(s.Snapshot() != vanilla, "game changed");
        Assert.Eq(FileOps.Md5(Path.Combine(s.Game, "asset/mr/PM05_00.webm")), FileOps.Md5(m31.Files["asset/mr/PM05_00.webm"]), "mod file in place");
        Assert.True(File.Exists(Path.Combine(s.State, "backup", "asset", "mr", "PM05_00.webm")), "original in backup");

        rep = d.Apply([]);
        Assert.True(rep.Success, string.Join(";", rep.Errors));
        Assert.Eq(rep.Removed, 4, "removed");
        Assert.Eq(s.Snapshot(), vanilla, "byte-identical vanilla, including folders");
        Assert.Eq(s.Store().LoadManifest().Entries.Count, 0, "manifest empty");
        Assert.True(!Directory.EnumerateFiles(s.Store().BackupDir, "*", SearchOption.AllDirectories).Any(), "backup folder empty");

        // and again, to be sure the cycle repeats cleanly
        d.Apply([deep, m31]);
        d.Apply([]);
        Assert.Eq(s.Snapshot(), vanilla, "second cycle vanilla");
    }

    public static void Idempotent()
    {
        using var s = new Sandbox();
        var m = s.InstallMod("Mod 31", ("mod/PM05_00.webm", 3000));
        var d = s.Deployer();
        d.Apply([m]);
        var rep = d.Apply([m]);
        Assert.Eq(rep.Deployed + rep.Removed, 0, "no work second time");
        Assert.Eq(rep.Unchanged, 1, "unchanged count");
    }

    public static void Conflicts()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var a = s.InstallMod("A", ("PM05_00.webm", 1111));
        var b = s.InstallMod("B", ("PM05_00.webm", 2222));
        var target = Path.Combine(s.Game, "asset/mr/PM05_00.webm");
        var d = s.Deployer();

        var rep = d.Apply([a, b]);
        Assert.Eq(rep.Conflicts.Single().Winner, "A", "top wins");
        Assert.Eq(new FileInfo(target).Length, 1111L, "A's file in game");

        rep = d.Apply([b, a]);
        Assert.Eq(rep.Conflicts.Single().Winner, "B", "reordered winner");
        Assert.Eq(new FileInfo(target).Length, 2222L, "B's file in game");
        Assert.Eq(rep.Removed, 1, "A removed");
        Assert.Eq(rep.Deployed, 1, "B deployed");

        d.Apply([]);
        Assert.Eq(s.Snapshot(), vanilla, "vanilla after conflict swap");
    }

    public static void ExternalChange()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var m = s.InstallMod("Mod 31", ("mod/PM05_00.webm", 3000));
        var d = s.Deployer(hardLinks: false);
        d.Apply([m]);

        // someone overwrites the deployed file (e.g. a game update)
        var target = Path.Combine(s.Game, "asset/mr/PM05_00.webm");
        File.Delete(target);
        Sandbox.Write(s.Game, "asset/mr/PM05_00.webm", 4444, "update");

        var rep = d.Apply([]);
        Assert.Eq(rep.Blocked.Count, 1, "blocked, not clobbered");
        Assert.Eq(new FileInfo(target).Length, 4444L, "foreign file left alone");
        Assert.Eq(s.Store().LoadManifest().Entries.Count, 1, "still tracked");

        rep = d.Apply([], force: true);
        Assert.True(rep.Success && rep.Blocked.Count == 0, "force works");
        Assert.Eq(s.Snapshot(), vanilla, "vanilla after forced restore");
    }

    public static int CrashesSimulated;
    public static void CrashEverywhere()
    {
        var steps = new[] { "deploy:journal", "deploy:backup", "deploy:place", "deploy:manifest",
                            "undeploy:journal", "undeploy:delete", "undeploy:restore", "undeploy:manifest" };
        foreach (var step in steps)
        {
            foreach (var hitNumber in new[] { 1, 2, 3 })
            {
                using var s = new Sandbox();
                var vanilla = s.Snapshot();
                var m31 = s.InstallMod("Mod 31", ("mod/PM05_00.webm", 3000));
                var stutter = s.InstallMod("Stutter", ("dinput8.dll", 500));
                var deep = s.InstallMod("Deep", ("asset/new/folder/x.bin", 50));
                var mods = new List<Mod> { m31, stutter, deep };

                // Crash = the process dies: the exception is thrown and NOTHING else runs (no catch, no recovery).
                var d = s.Deployer();
                var count = 0;
                d.Fault = name => { if (name == step && ++count == hitNumber) throw new ProcessDied(); };
                try
                {
                    if (step.StartsWith("undeploy"))
                    {
                        var setup = s.Deployer();
                        setup.Apply(mods);
                    }
                    CrashingApply(d, step.StartsWith("undeploy") ? [] : mods);
                }
                catch (ProcessDied)
                {
                    CrashesSimulated++;
                    Assert.True(s.Store().LoadJournal() != null || step.EndsWith("manifest") || step.EndsWith("journal"), $"[{step}] journal expected on disk");
                }

                // "Next start": a brand-new deployer recovers from the journal, then the user restores vanilla.
                var fresh = s.Deployer();
                var rep = fresh.Apply(mods);
                Assert.True(rep.Success, $"[{step}#{hitNumber}] re-apply errors: {string.Join(";", rep.Errors)}");
                Assert.Eq(rep.Blocked.Count, 0, $"[{step}#{hitNumber}] nothing blocked");
                Assert.Eq(s.Store().LoadManifest().Entries.Count, 3, $"[{step}#{hitNumber}] all deployed after recovery");
                rep = fresh.Apply([]);
                Assert.True(rep.Success, $"[{step}#{hitNumber}] restore errors: {string.Join(";", rep.Errors)}");
                Assert.Eq(s.Snapshot(), vanilla, $"[{step}#{hitNumber}] vanilla after crash + recovery");
                Assert.True(s.Store().LoadJournal() == null, $"[{step}#{hitNumber}] journal cleared");
            }
        }
        Console.WriteLine($"      ({CrashesSimulated} real crashes simulated)");
        Assert.True(CrashesSimulated >= 16, "too few crashes actually happened");
    }

    /// <summary>Runs Apply with in-process recovery switched off, so the disk is left exactly as a killed process would leave it.</summary>
    static void CrashingApply(Deployer d, IReadOnlyList<Mod> mods)
    {
        d.RecoverOnError = false;
        d.Apply(mods);
    }

    public static void ModLoader()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var loader = s.InstallMod("Mod Loader", ("dinput8.dll", 900), ("plugins/aot3_hook.dll", 100));
        // three normal (not "for Mod Loader") downloads that all bring a dinput8.dll
        var stutter = s.InstallMod("Stutter Reduction", ("dinput8.dll", 500));
        var titan = s.InstallMod("Titan Shift", ("dinput8.dll", 520), ("TitanShift/pace.bin", 10));
        var combat = s.InstallMod("Combat Uniform", ("dinput8.dll", 61));
        Assert.True(loader.IsModLoader, "loader detected");

        var d = s.Deployer();
        var rep = d.Apply([loader, stutter, titan, combat]);
        Assert.True(rep.Success, string.Join(";", rep.Errors));
        Assert.Eq(new FileInfo(Path.Combine(s.Game, "dinput8.dll")).Length, 900L, "loader owns dinput8.dll");
        Assert.Eq(new FileInfo(Path.Combine(s.Game, "Stutter Reduction.asi")).Length, 500L, "Stutter's dinput8 as .asi beside the exe");
        Assert.Eq(new FileInfo(Path.Combine(s.Game, "Titan Shift.asi")).Length, 520L, "Titan Shift's dinput8 as .asi, next to its TitanShift folder");
        Assert.Eq(new FileInfo(Path.Combine(s.Game, "Combat Uniform.asi")).Length, 61L, "Combat Uniform too");
        Assert.True(File.Exists(Path.Combine(s.Game, "TitanShift", "pace.bin")), "data folder beside the exe as usual");
        Assert.Eq(rep.Conflicts.Count, 0, "all three work together, no conflict");

        // Without the loader only one can be dinput8.dll: the top one, reported as a conflict
        rep = d.Apply([stutter, titan, combat]);
        Assert.Eq(new FileInfo(Path.Combine(s.Game, "dinput8.dll")).Length, 500L, "top of the list wins");
        Assert.True(!File.Exists(Path.Combine(s.Game, "Stutter Reduction.asi")), ".asi copies gone without the loader");
        Assert.Eq(rep.Conflicts.Single().Rel, "dinput8.dll", "conflict reported");

        d.Apply([]);
        Assert.Eq(s.Snapshot(), vanilla, "vanilla, plugins folder gone");
    }

    public static void BuiltInModLoader()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var ctx = new ManagerContext(s.Manager);
        var ex = new IArchiveExtractor[] { new ZipExtractor() };
        string Zip(string name, params (string path, int size)[] files)
        {
            var src = Path.Combine(s.Downloads, "src-" + Guid.NewGuid().ToString("N")[..6]);
            foreach (var (p, size) in files) Sandbox.Write(src, p, size, name + p);
            var zip = Path.Combine(s.Downloads, name);
            System.IO.Compression.ZipFile.CreateFromDirectory(src, zip);
            return zip;
        }

        var titan = ctx.Install(Zip("Titan Shift 24 1.1.2 2026-12-12T02-45Z VacE5qrZv.zip", ("dinput8.dll", 520), ("TitanShift/pace.bin", 10)), ex);
        var combat = ctx.Install(Zip("Combat Uniform Early Unlock (Deluxe Edition) 26 1 2026-12-11T17-35Z tu58WvErt.zip", ("dinput8.dll", 61)), ex);
        var loader = ctx.InstallModLoader(Zip("Mod Loader 13 1.0.5 2026-12-12T02-24Z EsT4l9ejH.zip",
            ("dinput8.dll", 900), ("plugins/aot3_hook.dll", 100), ("aot3mods/mods/aot3-modloader/README.md", 5)), ex);
        Assert.True(loader != null && ctx.ModLoader != null, "installed as the built-in Mod Loader");
        Assert.True(loader!.Folder.StartsWith(ctx.SystemDir, StringComparison.OrdinalIgnoreCase), "its files live in _system");
        var listed = ctx.LoadMods();
        Assert.True(!listed.Any(m => m.IsModLoader), "not in the mods list");
        Assert.Eq(listed.Count, 2, "the two mods are listed");

        // Tick only the two mods: the loader comes along by itself, so both run
        var effective = ctx.WithModLoader(listed);
        Assert.Eq(effective[0], ctx.ModLoader, "loader on top of what Apply gets");
        var rep = ctx.CreateDeployer().Apply(effective);
        Assert.True(rep.Success && rep.Conflicts.Count == 0, "applied, no dinput8 conflict");
        Assert.Eq(new FileInfo(Path.Combine(s.Game, "dinput8.dll")).Length, 900L, "dinput8.dll is the loader");
        Assert.True(File.Exists(Path.Combine(s.Game, Deployer.ProxyAsiName(titan))) && File.Exists(Path.Combine(s.Game, Deployer.ProxyAsiName(combat))), "both mods as .asi");

        // Turned off: only one dinput8 mod again
        ctx.Settings.UseModLoader = false;
        Assert.True(!ctx.WithModLoader(listed).Contains(ctx.ModLoader!), "off = not applied");
        ctx.Settings.UseModLoader = true;

        // Nothing ticked = vanilla, loader included
        Assert.Eq(ctx.WithModLoader([]).Count, 0, "no mods, no loader");
        Assert.True(ctx.RemoveModLoader() != null, "cannot delete it while it is in the game");
        Assert.True(ctx.CreateDeployer().Apply([]).Success, "restore");
        Assert.Eq(s.Snapshot(), vanilla, "vanilla");
        Assert.Eq(ctx.RemoveModLoader(), null, "removed once out of the game");
        Assert.True(ctx.ModLoader == null && !Directory.EnumerateDirectories(ctx.SystemDir).Any(), "gone from _system");

        // Dropped on the window like a normal mod: it moves into _system by itself
        ctx.Install(Zip("Mod Loader 13 1.0.6 2026-12-13T02-24Z ccccccccc.zip", ("dinput8.dll", 901), ("plugins/aot3_hook.dll", 100)), ex);
        listed = ctx.LoadMods();
        Assert.True(ctx.ModLoader?.Meta.Version == "1.0.6" && !listed.Any(m => m.IsModLoader), "adopted as the built-in loader");
        Assert.True(!ctx.Repo.LoadList().Order.Any(id => id.StartsWith("Mod Loader")), "and taken off the list");
    }

    public static void ModSettings()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var ctx = new ManagerContext(s.Manager);

        // Titan Shift: the gear finds its TitanShift.ini (made by the mod at its first start) and describes it
        var titan = s.InstallMod("Titan Shift", ("dinput8.dll", 520), ("TitanShift/pace.bin", 10));
        var noIntro = s.InstallMod("No-Intro", ("version.dll", 300), ("scripts/AOT3-No-Intro.ini", 0), ("scripts/AOT3-No-Intro.asi", 50));
        File.WriteAllText(Path.Combine(noIntro.Folder, "files", "scripts", "AOT3-No-Intro.ini"), ":: banner\r\n[NoIntro]\r\nSkipLogos=1\r\nLog=0\r\n");
        var mods = ctx.LoadMods();
        titan = mods.Single(m => m.Id == titan.Id);
        noIntro = mods.Single(m => m.Id == noIntro.Id);
        Assert.True(ctx.CreateDeployer().Apply([titan, noIntro]).Success, "apply");

        var ini = Path.Combine(s.Game, "TitanShift", "TitanShift.ini");
        File.WriteAllText(ini, "; Titan Shift settings.\r\n[TitanShift]\r\n; Keys (F1 to F12)\r\nKeyTransform=F10\r\n; How much tougher\r\nToughness=4\r\nHealth=1\r\n");
        var files = ModConfig.Find(titan, s.Game, s.Store().LoadManifest());
        var titanIni = files.Single(f => f.Rel == "TitanShift/TitanShift.ini");
        Assert.True(titanIni.Spec != null && titanIni.Spec.Settings.Any(x => x.Key == "BlowsToKill"), "described settings");

        // Editing keeps comments and order; a missing key is added to its section
        var doc = IniDocument.Load(ini);
        Assert.Eq(doc.Entries().First(e => e.Key == "KeyTransform").Comment, "Keys (F1 to F12)", "comment read as the explanation");
        doc.Set("TitanShift", "Toughness", "6");
        doc.Set("TitanShift", "BlowsToKill", "3");
        doc.Save(ini);
        var text = File.ReadAllText(ini);
        Assert.True(text.Contains("; How much tougher\r\nToughness=6") && text.Contains("BlowsToKill=3") && text.StartsWith("; Titan Shift settings."), "written in place");

        // A shipped .ini changed through the gear is the player's file: no "changed outside the manager"
        var shipped = ModConfig.Find(noIntro, s.Game, s.Store().LoadManifest()).Single(f => f.Rel == "scripts/AOT3-No-Intro.ini");
        Assert.True(shipped.Spec != null && shipped.FullPath.StartsWith(s.Game), "edited in the game while applied");
        var nd = IniDocument.Load(shipped.FullPath);
        nd.Set("NoIntro", "SkipLogos", "0");
        nd.Save(shipped.FullPath);
        ctx.AcceptPlayerEdit(shipped.Rel);
        var rep = ctx.CreateDeployer().Apply([titan, noIntro]);
        Assert.True(rep.Success && rep.Blocked.Count == 0, "not blocked after the edit");
        Assert.True(File.ReadAllText(shipped.FullPath).Contains("SkipLogos=0"), "edit kept");

        File.Delete(ini);
        ctx.CreateDeployer().Apply([]);
        Assert.Eq(s.Snapshot(), vanilla, "vanilla");
    }

    public static void FindModLoaderZip()
    {
        using var s = new Sandbox();
        var dl = Path.Combine(s.Dir, "Downloads");
        Directory.CreateDirectory(Path.Combine(dl, "aot3 mods"));
        Assert.Eq(KnownMods.FindModLoaderDownload(dl), null, "nothing there");

        File.WriteAllText(Path.Combine(dl, "aot3 mods", "Titan Shift 24 1.1.2 2026-12-12T02-45Z VacE5qrZv.zip"), "");
        File.WriteAllText(Path.Combine(dl, "Mod 13 1 2026-12-12T02-24Z aaaaaaaaa.zip"), "");          // id 13 but not titled Mod Loader... still "Mod"
        Assert.Eq(KnownMods.FindModLoaderDownload(dl), null, "other mods are not taken for it");

        var old = Path.Combine(dl, "aot3 mods", "Mod Loader 13 1.0.4 2026-12-11T10-00Z bbbbbbbbb.zip");
        var current = Path.Combine(dl, "Mod Loader 13 1.0.5 2026-12-12T02-24Z EsT4l9ejH.zip");
        File.WriteAllText(old, "");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));
        Assert.Eq(KnownMods.FindModLoaderDownload(dl), old, "found in a sub folder of Downloads");
        File.WriteAllText(current, "");
        Assert.Eq(KnownMods.FindModLoaderDownload(dl), current, "the newest download wins");
    }

    public static void PythonCaches()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var loader = s.InstallMod("Mod Loader", ("dinput8.dll", 900), ("plugins/aot3_hook.dll", 100),
            ("aot3mods/mods/aot3-gamestate/aot3_gamestate.py", 50), ("aot3mods/mods/aot3-gamestate/lib/aot_mem.py", 50));
        var d = s.Deployer();
        d.Apply([loader]);
        // the game ran: Python left its caches
        foreach (var dir in new[] { "aot3mods/mods/aot3-gamestate/__pycache__", "aot3mods/mods/aot3-gamestate/lib/__pycache__" })
        {
            Directory.CreateDirectory(Path.Combine(s.Game, dir));
            File.WriteAllText(Path.Combine(s.Game, dir, "x.cpython-312.pyc"), "cache");
        }
        var rep = d.Apply([]);
        Assert.True(!rep.Notes.Any(n => n.Contains("aot3mods")), "caches are not reported as foreign files");
        Assert.Eq(s.Snapshot(), vanilla, "vanilla: aot3mods folder gone with its caches");
    }

    public static void Requires()
    {
        using var s = new Sandbox();
        var loader = s.InstallMod("Mod Loader", ("dinput8.dll", 900), ("plugins/aot3_hook.dll", 100));
        var menu = s.InstallMod("Menu Creation", ("aot3mods/mods/aot3-menu/aot3_menu.py", 10));
        var ai = s.InstallMod("AI Companions", ("plugins/aot3_ai.dll", 10));
        menu.Meta.NexusId = 14;
        ai.Meta.NexusId = 15;
        var all = new List<Mod> { loader, menu, ai };

        var missing = Requirements.Missing([ai], all);
        Assert.Eq(missing.Count, 2, "AI Companions alone misses Mod Loader and Menu Creation");
        Assert.True(missing.All(x => x.Installed), "both are installed, just not ticked");
        Assert.Eq(Requirements.Missing([loader, menu, ai], all).Count, 0, "all ticked: nothing missing");
        Assert.Eq(Requirements.Missing([menu], [menu]).Single().Installed, false, "Mod Loader not installed");

        // Requirements from Nexus replace the built-in list
        ai.Meta.Requires = [new Requirement { NexusId = 13, Name = "Mod Loader" }];
        Assert.Eq(Requirements.Missing([loader, ai], all).Count, 0, "Nexus list used");
    }

    public static void LoaderStatus()
    {
        using var s = new Sandbox();
        var titan = s.InstallMod("Titan Shift", ("dinput8.dll", 520));
        var loader = s.InstallMod("Mod Loader", ("dinput8.dll", 900), ("plugins/aot3_hook.dll", 100));
        s.Deployer().Apply([loader, titan]);
        // what aot3_modloader.cpp WriteStatus() writes
        File.WriteAllText(Path.Combine(s.Game, ModLoaderStatus.FileName), """
        {
         "loader": "AOT3 Mod Loader",
         "version": 1,
         "pid": 1234,
         "written": "2026-12-12T05:40:00",
         "phase": "done",
         "settings": "defaults",
         "crash_dumps": true,
         "plugins": [
          {"file": "plugins\\aot3_hook.dll", "kind": "plugin", "state": "loaded", "error": 0, "init": true, "note": ""},
          {"file": "Titan Shift.asi", "kind": "dinput8-proxy", "state": "failed", "error": 126, "init": false, "note": ""}
         ]
        }
        """);
        var status = ModLoaderStatus.Read(s.Game)!;
        var byMod = status.ByMod(s.Store().LoadManifest());
        Assert.True(byMod[loader.Id].Single().Loaded, "hook loaded, matched to the Mod Loader mod");
        var failed = byMod[titan.Id].Single();
        Assert.True(failed.Failed && failed.Describe().Contains("a DLL it needs is missing"), "failure explained");
        File.Delete(Path.Combine(s.Game, ModLoaderStatus.FileName));
        s.Deployer().Apply([]);
    }

    public static void PlayerEditable()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var src = Path.Combine(s.Downloads, "menu");
        Sandbox.Write(src, "aot3mods/mods/aot3-menu/menu.py", 10, "m");
        Sandbox.Write(src, "aot3mods/mods/aot3-menu/hotkeys.json", 20, "h");
        Directory.CreateDirectory(Path.Combine(src, "aot3mods/mods/aot3-menu"));
        File.WriteAllText(Path.Combine(src, "aot3mods/mods/aot3-menu/files.json"), """{"files": {}, "player_editable": ["hotkeys.json"]}""");
        var mod = s.Repo().Install(src, "Menu Creation", "Menu Creation.zip", s.Index());
        Assert.True(mod.PlayerEditable.Contains("aot3mods/mods/aot3-menu/hotkeys.json"), "player_editable read");

        var d = s.Deployer();
        d.Apply([mod]);
        var inGame = Path.Combine(s.Game, "aot3mods/mods/aot3-menu/hotkeys.json");
        File.WriteAllText(inGame, "the player's own keys");
        Assert.True(File.ReadAllText(mod.Files["aot3mods/mods/aot3-menu/hotkeys.json"]) != "the player's own keys", "copied, so the mods folder keeps the original");

        var rep = d.Apply([mod]);
        Assert.True(rep.Success && rep.Blocked.Count == 0, "an edited player file is not 'changed outside the manager'");
        Assert.Eq(File.ReadAllText(inGame), "the player's own keys", "and it is kept");

        d.Apply([]);
        Assert.Eq(s.Snapshot(), vanilla, "vanilla after removal");
    }

    public static void CreatedDirs()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var loader = s.InstallMod("Mod Loader", ("dinput8.dll", 900), ("plugins/aot3_hook.dll", 100));
        var d = s.Deployer();
        d.Apply([loader]);
        File.WriteAllText(Path.Combine(s.Game, "plugins", "log.txt"), "written by the mod at runtime");

        var rep = d.Apply([]);
        Assert.True(rep.Notes.Any(n => n.Contains("plugins")), "foreign file reported");
        Assert.True(File.Exists(Path.Combine(s.Game, "plugins", "log.txt")), "foreign file not deleted");
        File.Delete(Path.Combine(s.Game, "plugins", "log.txt"));
        d.Apply([]);
        Assert.Eq(s.Snapshot(), vanilla, "folder removed once empty");
    }

    public static void ReadOnly()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var target = Path.Combine(s.Game, "asset/mr/PM05_00.webm");
        File.SetAttributes(target, FileAttributes.ReadOnly);
        var m = s.InstallMod("Mod 31", ("PM05_00.webm", 3000));
        File.SetAttributes(m.Files["asset/mr/PM05_00.webm"], FileAttributes.ReadOnly);
        var d = s.Deployer();
        var rep = d.Apply([m]);
        Assert.True(rep.Success, string.Join(";", rep.Errors));
        rep = d.Apply([]);
        Assert.True(rep.Success, string.Join(";", rep.Errors));
        Assert.Eq(s.Snapshot(), vanilla, "vanilla with read-only files");
        Assert.True(File.Exists(m.Files["asset/mr/PM05_00.webm"]), "mod source untouched");
    }

    public static void Verify()
    {
        using var s = new Sandbox();
        var list = s.OriginalList();
        var full = VanillaVerifier.Full(s.Game, s.Store(), list, [s.Manager]);
        Assert.True(full.IsVanilla && full.Extra.Count == 0, "clean game is vanilla");

        // A copy with more files than the list (other languages, its own extras) is still vanilla
        Sandbox.Write(s.Game, "asset/fdata/release/deDE/0xd4e2f726.fdata", 100, "lang");
        Sandbox.Write(s.Game, "some_launcher_settings.ini", 10, "x");
        Assert.True(VanillaVerifier.Full(s.Game, s.Store(), list, [s.Manager]) is { IsVanilla: true, Extra.Count: 0 }, "extra game files are not mod leftovers");

        // The built-in list ships inside the manager
        Assert.True(VanillaVerifier.BuiltInList.Count > 1600, "built-in list loaded");
        Assert.True(VanillaVerifier.BuiltInList.All(f => !f.Rel.Equals("AOT3.exe", StringComparison.OrdinalIgnoreCase) &&
                                                         !f.Rel.StartsWith("steam_api", StringComparison.OrdinalIgnoreCase)), "no exe / Steam API files in it");

        var m = s.InstallMod("Mod 31", ("PM05_00.webm", 3000));
        var st = s.InstallMod("Stutter", ("dinput8.dll", 500));
        var d = s.Deployer();
        d.Apply([m, st]);
        full = VanillaVerifier.Full(s.Game, s.Store(), list, [s.Manager]);
        Assert.True(!full.IsVanilla, "modded game is not vanilla");
        Assert.True(full.Mismatched.Contains("asset/mr/PM05_00.webm"), "replaced file found");
        Assert.True(full.Extra.Contains("dinput8.dll"), "added file found");
        var quick = VanillaVerifier.Quick(s.Game, s.Store());
        Assert.Eq(quick.AppliedFiles, 2, "quick sees applied files");

        d.Apply([]);
        quick = VanillaVerifier.Quick(s.Game, s.Store());
        Assert.True(quick.IsVanilla && quick.Checked == 1, "quick vanilla after restore");
        full = VanillaVerifier.Full(s.Game, s.Store(), list, [s.Manager]);
        Assert.True(full.IsVanilla && full.Extra.Count == 0, "full vanilla after restore");
    }

    public static void CopyMode()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        var m = s.InstallMod("Mod 31", ("PM05_00.webm", 3000));
        var d = s.Deployer(hardLinks: false);
        d.Apply([m]);
        // with a copy, editing the game file must not touch the mod's own file
        var before = FileOps.Md5(m.Files["asset/mr/PM05_00.webm"]);
        d.Apply([]);
        Assert.Eq(FileOps.Md5(m.Files["asset/mr/PM05_00.webm"]), before, "mod file unchanged");
        Assert.Eq(s.Snapshot(), vanilla, "vanilla in copy mode");
    }

    public static void RealMods(string indexFile, string extractedMods)
    {
        var idx = GameIndex.FromList("/game", File.ReadAllLines(indexFile));
        foreach (var modDir in Directory.EnumerateDirectories(extractedMods))
        {
            var rels = Directory.EnumerateFiles(modDir, "*", SearchOption.AllDirectories).Select(f => RelPath.FromFull(modDir, f));
            var r = ModMapper.Map(rels, idx);
            Console.WriteLine($"      {Path.GetFileName(modDir)}:");
            foreach (var (target, src) in r.Map) Console.WriteLine($"        {src}  ->  {target}  ({(idx.Files.Contains(target) ? "replaces original" : "new file")})");
            foreach (var w in r.Warnings) Console.WriteLine($"        ! {w}");
            Assert.True(r.Unmapped.Count == 0, "unmapped files in " + modDir);
        }
        Assert.True(ModMapper.Map(["0xd4e2f726.fdata"], idx).Unmapped.Count == 1, "ambiguous name is not guessed");

        // Exact layouts of every archive in Downloads\aot3 mods (read from the real files)
        var real = new Dictionary<string, string[]>
        {
            ["Mod 21"] = ["Mod/PM99_99.webm"],
            ["Mod 22"] = ["Mod/PM99_99.webm"],
            ["Mod 31"] = ["mod/PM05_00.webm"],
            ["Stutter Reduction"] = ["dinput8.dll"],
            ["Titan Shift"] = ["dinput8.dll", "TitanShift/README.txt", "TitanShift/pace.bin"],
            ["Combat Uniform"] = ["source/BUILD.txt", "source/CombatUnlock.c", "source/kernel32.def", "source/test_patch.c", "dinput8.dll", "README.txt"],
        };
        var expect = new Dictionary<string, string[]>
        {
            ["Mod 21"] = ["asset/mr/PM99_99.webm"],
            ["Mod 22"] = ["asset/mr/PM99_99.webm"],
            ["Mod 31"] = ["asset/mr/PM05_00.webm"],
            ["Stutter Reduction"] = ["dinput8.dll"],
            ["Titan Shift"] = ["dinput8.dll", "TitanShift/pace.bin"],
            ["Combat Uniform"] = ["dinput8.dll"],
        };
        foreach (var (name, files) in real)
        {
            var r = ModMapper.Map(files, idx);
            var got = r.Map.Keys.OrderBy(k => k).ToArray();
            Console.WriteLine($"      {name}: {string.Join(", ", got)}   (docs: {r.Docs.Count}, unmapped: {r.Unmapped.Count})");
            Assert.Eq(string.Join("|", got), string.Join("|", expect[name].OrderBy(k => k)), name + " targets");
            Assert.Eq(r.Unmapped.Count, 0, name + " unmapped");
        }
    }

    public static void AppFlow()
    {
        using var s = new Sandbox();
        var vanilla = s.Snapshot();
        // The exe passes AppContext.BaseDirectory, which ends with a separator. Fresh folder, no settings.json yet.
        var fresh = new ManagerContext(s.Manager + Path.DirectorySeparatorChar);
        Assert.Eq(fresh.GamePath, s.Game, "fresh install finds the game even with a trailing separator");
        var ctx = new ManagerContext(s.Manager);
        Assert.Eq(ctx.GamePath, s.Game, "game auto-detected from the parent folder");
        Assert.True(!ctx.SetupWarnings().Any(), "same drive, no warning");

        // a real .zip like the Stutter Reduction download
        var zipSrc = Path.Combine(s.Downloads, "zipsrc");
        Sandbox.Write(zipSrc, "dinput8.dll", 500, "stutter");
        var zip = Path.Combine(s.Downloads, "Stutter Reduction V 1 17 1.0 2026-12-10T18-33Z GXtS25MLr.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(zipSrc, zip);
        // an already-extracted folder like Mod 31
        var folder = Path.Combine(s.Downloads, "Mod 31");
        Sandbox.Write(folder, "mod/PM05_00.webm", 3000, "m31");

        var ex = new IArchiveExtractor[] { new ZipExtractor() };
        var a = ctx.Install(zip, ex);
        var b = ctx.Install(folder, ex);
        Assert.Eq(a.Id, "Stutter Reduction V 1", "zip name cleaned");
        Assert.Eq(a.Meta.NexusId, 17, "nexus id kept");
        Assert.Eq(a.Meta.Version, "1.0", "version from the file name");
        Assert.Eq(b.Id, "Mod 31", "folder name kept");
        Assert.True(File.Exists(folder + "/mod/PM05_00.webm"), "installing a folder does not move the user's files");
        Assert.True(!Directory.EnumerateFileSystemEntries(ctx.TempDir).Any(), "temp cleaned");

        var mods = ctx.LoadMods();
        ctx.SaveList(mods.Select(m => (m.Id, true)));
        var enabled = ctx.LoadMods().Where(m => ctx.EnabledIds().Contains(m.Id)).ToList();
        Assert.Eq(enabled.Count, 2, "both ticked");
        Assert.True(ctx.HasPendingChanges(enabled), "pending before apply");

        var rep = ctx.CreateDeployer().Apply(enabled);
        Assert.True(rep.Success && rep.Deployed == 2, "applied");
        Assert.True(!ctx.HasPendingChanges(ctx.LoadMods().Where(m => ctx.EnabledIds().Contains(m.Id)).ToList()), "nothing pending after apply");
        Assert.True(ctx.DeleteMod(b) != null, "cannot delete an applied mod");

        // scanning the game while modded must not treat the added dinput8.dll as an original
        Assert.True(!ctx.ScanGame().Files.Contains("dinput8.dll"), "added files hidden from the index");

        ctx.SaveList(mods.Select(m => (m.Id, false)));
        rep = ctx.CreateDeployer().Apply([]);
        Assert.True(rep.Success, "restored");
        Assert.Eq(s.Snapshot(), vanilla, "vanilla after the full app flow");
        Assert.True(ctx.DeleteMod(b) == null && !Directory.Exists(b.Folder), "delete works once unapplied");

        // a zip with a path that escapes must be refused
        var evil = Path.Combine(s.Downloads, "evil.zip");
        using (var z = System.IO.Compression.ZipFile.Open(evil, System.IO.Compression.ZipArchiveMode.Create))
            z.CreateEntry("../../outside.dll");
        var refused = false;
        try { ctx.Install(evil, ex); } catch (InvalidDataException) { refused = true; }
        Assert.True(refused && !File.Exists(Path.Combine(s.Dir, "outside.dll")), "zip-slip refused");
        Assert.Eq(s.Snapshot(), vanilla, "still vanilla");
    }

    public static void Names()
    {
        Assert.Eq(ModRepository.CleanDownloadName("Stutter Reduction V 1 17 1.0 2026-12-10T18-33Z GXtS25MLr.zip"), "Stutter Reduction V 1", "nexus new style");
        Assert.Eq(ModRepository.CleanDownloadName("Mod 31 1 2026-12-11T22-07Z zkn0IhQ2k.rar"), "Mod 31", "generic title keeps the id");
        Assert.Eq(ModRepository.CleanDownloadName("Titan Shift-24-1-0-1765400000.zip"), "Titan Shift", "nexus classic style");
        Assert.Eq(ModRepository.ParseDownloadName("Titan Shift 24 1.1.1 2026-12-11T22-04Z lFVMtcLPf.zip"), ("Titan Shift", (int?)24, (string?)"1.1.1"), "id + version");
        Assert.Eq(ModRepository.ParseDownloadName("Combat Uniform Early Unlock (Standard Edition) 26 1 2026-12-11T20-14Z iGXnyupNj.zip"),
            ("Combat Uniform Early Unlock (Standard Edition)", (int?)26, (string?)"1"), "brackets in title");
        Assert.Eq(ModRepository.ParseDownloadName("my_mod.zip"), ("my mod", (int?)null, (string?)null), "not from Nexus");
        Assert.Eq(ModRepository.SafeId("a/b:c*?"), "a b c", "safe id");
    }
}

sealed class ProcessDied : Exception { public ProcessDied() : base("simulated crash") { } }

