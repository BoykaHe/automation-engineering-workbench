using System.Xml.Linq;
using System;
using TiaMcp.Adapters.Native.Plc;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaMcp.Adapters.Contracts;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    /// <summary>
    /// Shared typed PLC operations for the selected release.
    /// Native acceptance is tracked in docs/reference/real-machine-ledger.md.
    /// The host supplies exact assembly resolution and one release-specific owner thread.
    /// </summary>
    public sealed partial class AdapterRoot : IDisposable
    {
        // UMAC credentials (V15.1+) are optional; the password is converted to SecureString here and never logged or echoed.
        public PlcMutationResult OpenProject(string path, bool dryRun = true, string umacUserName = "", string umacPassword = "", string umacUserType = "",
            string openMode = "primary")
        {
            if (openMode == "secondary") return OpenSecondaryProject(path, dryRun, umacUserName, umacPassword, umacUserType);
            if (openMode != "primary") throw new AdapterPreconditionException("openMode must be primary or secondary.", "openMode");
            var p = Portal();
            lifecycle.RequireUnbound("OpenProject");
            bool session=PlcLifecyclePolicy.IsSessionFile(ReleaseKey,path);
            PlcLifecyclePolicy.RequireLocalSessionExecution(session,dryRun);
            var input = new FileInfo(TiaMcp.Shared.NativeInputPolicy.FullPath(Path.GetFullPath(path)));
            if (!input.Exists) throw new AdapterPreconditionException("Project file does not exist.", "path", true, new FileNotFoundException());
            if (p.Projects.Any(x => string.Equals(x.Path.FullName, input.FullName, StringComparison.OrdinalIgnoreCase)))
                throw new AdapterPreconditionException("Project is already open; bind it explicitly instead.","path");
#if PROJECT_MULTIUSER
            if(p.LocalSessions.Any(s=>string.Equals(s.Project.Path.FullName,input.FullName,StringComparison.OrdinalIgnoreCase)))
                throw new AdapterPreconditionException("Local session already open; bind it explicitly.","path");
#endif
            RequireNoOpenProject(p, "OpenProject");
            using var login = ProjectLifecycleOperations.UmacCredentialsFor(umacUserName, umacPassword, umacUserType, "umacUserName");
            if (!dryRun)
            {
#if PROJECT_MULTIUSER
                if(session) { sessionContext.SetLocalSession(OpennessRefusalMapping.Run("open", login.Given, () => p.LocalSessions.Open(input)));
                    sessionContext.SetProject(sessionContext.LocalSession!.Project); }
                else
#endif
                    sessionContext.SetProject(OpenProjectFile(p, input, login));
                lifecycle.Bound(sessionContext.Project!.Path.FullName,true,session);
            }
            var result=Mutation("OpenProject",dryRun); result.ProjectFile=dryRun ? input.FullName : sessionContext.Project!.Path.FullName; return result;
        }
        private static EngineeringProject OpenProjectFile(TiaPortal connection, FileInfo input, UmacLogin login)
        {
#if PROJECT_UMAC
            using (login.Authenticate(connection))
                return OpennessRefusalMapping
                    .Run("open", login.Given, () => login.Delegate == null ? connection.Projects.Open(input) : connection.Projects.Open(input, login.Delegate));
#else
            return OpennessRefusalMapping.Run("open", login.Given, () => connection.Projects.Open(input));
#endif
        }
        public PlcMutationResult CreateProject(string directoryPath, string projectName, bool dryRun = true)
        {
            var p = Portal();
            PlcFoundationPolicy.RequireName(projectName);
            lifecycle.RequireUnbound("CreateProject");
            var parent = new DirectoryInfo(TiaMcp.Shared.NativeInputPolicy.FullPath(Path.GetFullPath(directoryPath)));
            if (!parent.Exists || Directory.Exists(Path.Combine(parent.FullName, projectName)) || File.Exists(Path.Combine(parent.FullName, projectName)))
                throw new AdapterPreconditionException("Use an existing parent directory and a new project name.",!parent.Exists ? "directoryPath"
                        : "projectName");
            var expected=PlcLifecyclePolicy.CreationFile(ReleaseKey,parent.FullName,projectName);
            RequireNoOpenProject(p, "CreateProject");
            if (!dryRun) {
                sessionContext.SetProject(OpennessRefusalMapping.Run("create", false, () => p.Projects.Create(parent, projectName)));
                lifecycle.Bound(sessionContext.Project!.Path.FullName,true,false);
            }
            var result=Mutation("CreateProject",dryRun); result.ProjectFile=dryRun ? expected : sessionContext.Project!.Path.FullName; return result;
        }
        public PlcMutationResult SaveProject(bool dryRun = true)
        {
            PlcLifecyclePolicy.RequireLocalSessionExecution(lifecycle.IsLocalSession,dryRun);
            var p = Project();
            if (!dryRun)
            {
#if PROJECT_MULTIUSER
                if(sessionContext.LocalSession!=null) OpennessRefusalMapping.Save(() => sessionContext.LocalSession.Save()); else
#endif
                    OpennessRefusalMapping.Save(() => ((Project)p).Save());
            }
            return Mutation("SaveProject", dryRun);
        }
    }
}
