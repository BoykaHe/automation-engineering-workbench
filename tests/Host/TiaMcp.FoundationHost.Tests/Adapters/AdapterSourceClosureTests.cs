using System.Diagnostics;
using System.Text.Json;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.PlcWorker;

internal static class AdapterSourceClosureTests
{
    // Source inventory plus actual MSBuild item evaluation; never substitutes for a typed native build.
    internal static void Run(Action<bool,string> check,[CallerFilePath] string currentFile="")
    {
        var src=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(currentFile)!,"../../../../src"));
        var props=XDocument.Load(Path.Combine(src,"Openness/Adapters/build/Adapter.Sources.props"));
        bool IsPrimitive(XElement item)=>(string?)item.Attribute("Primitive")=="true";
        var files=props.Descendants("AdapterSource").Where(item=>!IsPrimitive(item)).Select(x=>(string)x.Attribute("Include")!).Select(path=>
        {
            check(path.StartsWith("$(AdapterSourceRoot)/",StringComparison.Ordinal),"Adapter source uses verified source root");
            return Path.GetFullPath(Path.Combine(src,path.Substring("$(AdapterSourceRoot)/".Length)));
        }).ToArray();
        // The domain primitives (formerly src/Core/Shared/shared-native) are AdapterSource items marked Primitive="true" (ARCH-4E-3).
        var primitives=props.Descendants("AdapterSource").Where(IsPrimitive).Select(item=>
        {
            var include=(string)item.Attribute("Include")!;
            check(include.StartsWith("$(AdapterSourceRoot)/",StringComparison.Ordinal)
                && include.IndexOfAny(new[]{'*','?'})<0,"Domain primitive is an explicit source path: "+include);
            return Path.GetFullPath(Path.Combine(src,include.Substring("$(AdapterSourceRoot)/".Length)));
        }).ToArray();
        // The eight primitives are pinned by name: one more or one fewer is a design change, not an inventory edit.
        var pinned=new[]{"Openness/Adapters/Native/Hardware/HardwarePrimitives.cs","Openness/Adapters/Native/Plc/PlcBlockPrimitives.cs",
            "Openness/Adapters/Native/Plc/PlcDocumentPrimitives.cs","Openness/Adapters/Native/Plc/WatchTechnologyPrimitives.cs",
            "Openness/Adapters/Native/Plc/WatchTechnologyPrimitives.Technology.cs","Openness/Adapters/Native/Session/SessionCallbackPrimitives.cs",
            "Openness/Adapters/Native/Session/SessionProcessIdentity.cs","Openness/Adapters/Native/Vci/VersionControlPrimitives.cs"};
        check(primitives.Select(path=>Path.GetRelativePath(src,path).Replace('\\','/')).Order(StringComparer.Ordinal)
            .SequenceEqual(pinned.Order(StringComparer.Ordinal)),"Adapter primitives are exactly the eight pinned domain primitives");
        files=files.Concat(primitives).ToArray();
        check(files.Length==files.Distinct(StringComparer.Ordinal).Count(),"Explicit adapter source inventory has no duplicates");
        CheckEvaluatedCompileItems(src,files,primitives,check);
        // Primitive source selection is owned by the adapter projects.
        var code=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var path in files)
        {
            var relative=Path.GetRelativePath(src,path).Replace('\\','/');
            check(File.Exists(path),"Adapter source exists: "+relative);
            code[relative]=File.ReadAllText(path);
        }
        foreach(var folder in new[]{"Native","Policy"})
            foreach(var file in Directory.GetFiles(Path.Combine(src,"Openness","Adapters",folder),"*.cs",SearchOption.AllDirectories))
                check(code.ContainsKey(Path.GetRelativePath(src,file).Replace('\\','/')),"Every native source/policy has explicit adapter inclusion: "+Path.GetFileName(file));
        foreach(var type in typeof(TiaMcp.Adapters.PlcObjectInfo).Assembly.GetExportedTypes().Where(t=>t.Namespace=="TiaMcp.Adapters"))
            check(!code.Values.Any(text=>Regex.IsMatch(text,@"\b(?:class|enum)\s+"+Regex.Escape(type.Name)+@"\b")),"Moved DTO is not recompiled in adapters: "+type.Name);
        HashSet<string> Methods(IEnumerable<string> texts)=>Regex
            .Matches(string.Join("\n",texts),@"public\s+(?:[\w<>?\[\],]+\s+)+([A-Za-z]+)\s*\(")
            .Select(m=>m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        // Native helper methods with the same names are not worker dispatch entries.
        // Facade forwarding must not hide an omitted engine implementation.
        // The root operations live in the facade classes their registry rows name (the engine and, since ARCH-4D, the PLC domain
        // classes); each operation must be declared in a source of its own row's facade class.
        string ClassName(string facade)=>facade[(facade.LastIndexOf('.')+1)..];
        bool Declares(string text,string type)=>Regex.IsMatch(text,@"\bclass\s+"+Regex.Escape(type)+@"\b");
        var rootFacades=WorkerOperations.Facades.Where(row=>row.Prefix.Length==0).Select(row=>ClassName(row.Facade))
            .Distinct(StringComparer.Ordinal).ToArray();
        check(rootFacades.Contains("AdapterRoot"),"Root facade classes include the session owner");
        var engineCode=code.Where(x=>!x.Key.EndsWith("/OpennessAdapter.cs",StringComparison.Ordinal)
            && rootFacades.Any(type=>Declares(x.Value,type))).ToDictionary(x=>x.Key,x=>x.Value);
        var engineMethods=engineCode.ToDictionary(x=>x.Key,x=>Methods(new[]{x.Value}));
        var all=engineMethods.Values.SelectMany(methods=>methods).ToHashSet(StringComparer.Ordinal);
        foreach(var op in WorkerOperations.Names)
        {
            var facade=ClassName(WorkerOperations.FacadeOf("",op));
            var own=engineCode.Where(x=>Declares(x.Value,facade)).SelectMany(x=>engineMethods[x.Key]).ToHashSet(StringComparer.Ordinal);
            check(all.Contains(op) && own.Contains(op),"Worker operation exists in actual adapter source inventory: "+op);
        }
        // Simulated source omissions must be caught for every operation-bearing module.
        foreach(var entry in engineCode)
        {
            var owned=engineMethods[entry.Key].Intersect(WorkerOperations.Names,StringComparer.Ordinal).ToArray();
            if(owned.Length==0) continue;
            var without=engineMethods.Where(x=>x.Key!=entry.Key).SelectMany(x=>x.Value).ToHashSet(StringComparer.Ordinal);
            check(owned.Any(op=>!without.Contains(op)),"Omitting operation module is detected: "+entry.Key);
        }
    }
    // Evaluation only: no targets, restore, native compiler, worker, or Siemens assembly load.
    private static void CheckEvaluatedCompileItems(string src,string[] files,string[] primitives,Action<bool,string> check)
    {
        var adapters=Path.Combine(src,"Openness","Adapters");
        // One adapter project, evaluated once per release key of the release matrix.
        var project=Path.Combine(adapters,"TiaMcp.Adapter.csproj");
        var keys=XDocument.Load(Path.Combine(src,"../eng/msbuild/TiaReleases.props")).Descendants("TiaRelease")
            .Select(row=>(string)row.Attribute("Include")!).ToArray();
        check(keys.Length==9 && keys.Distinct(StringComparer.Ordinal).Count()==9,"Evaluate all nine exact adapter projects");
        var others=Directory.GetFiles(adapters,"*.csproj",SearchOption.AllDirectories)
            .Where(path=>!Path.GetRelativePath(adapters,path).Split('\\','/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder))
            .Where(path=>!string.Equals(Path.GetFullPath(path),Path.GetFullPath(project),StringComparison.OrdinalIgnoreCase)).ToArray();
        check(File.Exists(project) && others.Length==0,"No other adapter project under src/Openness/Adapters: "+string.Join(", ",others));
        var comparer=OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
        var expected=files.ToHashSet(comparer);
        foreach(var key in keys)
        {
            var release="TiaMcp.Adapter.csproj -p:TiaReleaseKey="+key;
            var start=new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")??"dotnet")
            {
                WorkingDirectory=adapters,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true
            };
            foreach(var argument in new[]{"msbuild",project,"-nologo","-p:TiaReleaseKey="+key,
                "-getItem:Compile,AdapterSource,ProjectReference","-getProperty:DefineConstants","-getProperty:AssemblyName"})
                start.ArgumentList.Add(argument);
            start.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"]="false";
            start.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"]="false";
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"]="1";
            var process=TiaMcp.BuildCommon.ProcessDeadline.Capture(start,60000);
            var stdout=process.StandardOutput;
            var stderr=process.StandardError;
            // The evaluation JSON carries volatile item metadata (AccessedTime); keep it out of the label of a passing row.
            check(process.ExitCode==0,"Adapter MSBuild evaluation succeeded: "+release+(process.ExitCode==0?"":"\n"+stderr+stdout));
            using var result=JsonDocument.Parse(stdout);
            var items=result.RootElement.GetProperty("Items");
            string[] Paths(string item,bool primitiveOnly=false)=>items.GetProperty(item).EnumerateArray()
                .Where(value=>!primitiveOnly || (value.TryGetProperty("Primitive",out var flag) && flag.GetString()=="true"))
                .Select(value=>Path.GetFullPath(value.GetProperty("FullPath").GetString()!)).ToArray();
            var sources=Paths("AdapterSource");
            check(primitives.ToHashSet(comparer).SetEquals(Paths("AdapterSource",primitiveOnly:true)),"Adapter imports every explicit domain primitive: "+release);
            check(result.RootElement.GetProperty("Properties").GetProperty("AssemblyName").GetString()=="TiaMcp.Adapter."+key,
                "Adapter assembly name is per release: "+release);
            var compile=Paths("Compile");
            var contracts=Path.Combine(src,"Openness","Adapters.Contracts");
            check(Paths("ProjectReference").Count(path=>comparer.Equals(path,Path.Combine(contracts,"TiaMcp.Adapters.Contracts.csproj")))==1,"Adapter references Contracts exactly once: "+release);
            check(!compile.Any(path=>path.StartsWith(contracts+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)),"Adapter does not source-link contract DTOs: "+release);
            check(result.RootElement.GetProperty("Properties").GetProperty("DefineConstants").GetString()!.Split(';').Contains("TIA_ADAPTER_INTERNAL_VERSIONING"),"Adapter version catalog copies are internal: "+release);
            check(!Paths("ProjectReference").Any(path=>path.Contains("TiaOpenness.Core",StringComparison.Ordinal)
                || path.Contains("TiaOpenness.Contracts",StringComparison.Ordinal)),"Studio native code does not depend on legacy host/JSON contracts: "+release);
            var defines=result.RootElement.GetProperty("Properties").GetProperty("DefineConstants").GetString()!.Split(';');
            check(defines.Contains("OPENNESS_VCI")==!new[]{"14sp1","15.1"}.Contains(key),"Studio VCI release support: "+release);
            check(defines.Contains("OPENNESS_VCI_INITIAL")==new[]{"16","17"}.Contains(key),"Studio initial VCI support: "+release);
            check(defines.Contains("OPENNESS_VCI_MODERN")==new[]{"20","21","21.1"}.Contains(key),"Studio modern VCI support: "+release);
            check(expected.SetEquals(sources),"Evaluated adapter inventory matches explicit allowlist: "+release);
            check(sources.Length==sources.Distinct(comparer).Count(),"Evaluated adapter inventory has no duplicates: "+release);
            foreach(var source in expected)
                check(compile.Count(path=>comparer.Equals(path,source))==1,"Allowlisted source is compiled exactly once: "+release+" / "+Path.GetFileName(source));
            foreach(var name in new[]{"PlcDeviceAdd.cs","PlcDeviceAddPolicy.cs"})
                check(compile.Any(path=>comparer.Equals(path,Path.Combine(src,"Openness","Adapters","Native","Hardware",name))),
                    "Device-add source survives MSBuild item evaluation: "+release+" / "+name);
        }
        var studio=Path.GetFullPath(Path.Combine(src,"Studio/Openness"));
        foreach(var name in new[]{"EngineeringExtensions","HmiNavigator","OpennessSession","OpennessVersionControl","PlcNavigator"})
            check(!File.Exists(Path.Combine(studio,name+".cs")),"Studio native source has one owner: "+name);
        check(!Directory.Exists(studio),"Studio Openness projects are deleted (ARCH-2B)");
    }
}
