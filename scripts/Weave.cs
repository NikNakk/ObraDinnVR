using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using static Mono.Cecil.Cil.OpCodes;

// Rewrite only a fresh local copy of the exact supported game build.
static class Weave
{
    static ModuleDefinition game;
    static TypeDefinition driver;
    static MethodDefinition Find(string owner, string name) =>
        game.GetType(owner).Methods.Single(m => m.Name == name);

    static TypeReference Import(TypeReference t) =>
        t.Scope.Name == game.Assembly.Name.Name ? game.GetType(t.FullName) : game.ImportReference(t);

    static MethodReference Hook(string name)
    {
        var source = driver.Methods.Single(m => m.Name == name && m.IsStatic && m.IsPublic);
        var hook = new MethodReference(name, Import(source.ReturnType), game.ImportReference(driver));
        foreach (var p in source.Parameters) hook.Parameters.Add(new ParameterDefinition(Import(p.ParameterType)));
        return hook;
    }

    static void ReplaceBody(string owner, string name, string hook)
    {
        var method = Find(owner, name);
        method.Body = new MethodBody(method);
        var il = method.Body.GetILProcessor();
        il.Emit(Call, Hook(hook));
        il.Emit(Ret);
    }

    static int Swap(string owner, string method, string target, string hook, bool loadThis = false)
    {
        var body = Find(owner, method).Body;
        var calls = body.Instructions.Where(i => (i.OpCode == Call || i.OpCode == Callvirt) &&
            i.Operand is MethodReference m && m.DeclaringType.FullName + "::" + m.Name == target).ToArray();
        if (calls.Length == 0) throw new InvalidOperationException(target);
        foreach (var i in calls)
        {
            if (loadThis) body.GetILProcessor().InsertBefore(i, Instruction.Create(Ldarg_0));
            i.OpCode = Call;
            i.Operand = Hook(hook);
        }
        return calls.Length;
    }

    static void Guard(string owner, string name, string hook, params OpCode[] args)
    {
        var il = Find(owner,name).Body.GetILProcessor();
        var start = il.Body.Instructions[0];
        foreach (var arg in args) il.InsertBefore(start, Instruction.Create(arg));
        il.InsertBefore(start, Instruction.Create(Call, Hook(hook)));
        il.InsertBefore(start, Instruction.Create(Brfalse, start));
        il.InsertBefore(start, Instruction.Create(Ret));
    }

    static void TrackEffects()
    {
        // The game selects one target using the gameplay camera. Preserve that decision
        // across the two renders, including its fade, timing and visibility rules.
        var m = Find("Sparkle", "ShowBestSparkle");
        var il = m.Body.GetILProcessor();
        var next = m.Body.Instructions.Single(i => i.OpCode == Stfld &&
            i.Operand is FieldReference field && field.Name == "sparkleScreenPos").Next;
        if (m.Body.Variables[3].VariableType.FullName != "Sparkle" ||
            m.Body.Variables[5].VariableType.FullName != "UnityEngine.Vector3")
            throw new InvalidOperationException("Unexpected marker selection locals");
        il.InsertBefore(next, Instruction.Create(Ldarg_0));
        il.InsertBefore(next, Instruction.Create(Ldloc_3));
        il.InsertBefore(next, Instruction.Create(Ldloc, m.Body.Variables[5]));
        il.InsertBefore(next, Instruction.Create(Call, Hook("RememberSparkle")));
        Swap("Sky", "LateUpdate", "UnityEngine.Material::SetFloat", "RememberSky", true);

        // Align OneBit's closing curtain center to each eye's optical center when not world-anchored.
        var curtainType = game.GetType("OneBit").NestedTypes.Single(t => t.Name == "CurtainSettings");
        var getParams0 = curtainType.Methods.Single(cm => cm.Name == "GetParams0");
        var cil = getParams0.Body.GetILProcessor();
        var retInst = getParams0.Body.Instructions.Single(i => i.OpCode == Ret);
        var tmpVec = new VariableDefinition(getParams0.ReturnType);
        getParams0.Body.Variables.Add(tmpVec);
        cil.InsertBefore(retInst, Instruction.Create(Stloc, tmpVec));
        cil.InsertBefore(retInst, Instruction.Create(Ldarg_0));
        cil.InsertBefore(retInst, Instruction.Create(Ldloc, tmpVec));
        cil.InsertBefore(retInst, Instruction.Create(Call, Hook("FixCurtain")));
    }

    static void Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("Run the Obra Dinn VR launcher to stage the game.");
        ShaderPatch.Build(args[3], args[4]);
        using (var resolver = new DefaultAssemblyResolver())
        {
            resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(args[0]));
            resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(args[1]));
            using (var g = ModuleDefinition.ReadModule(args[0], new ReaderParameters { AssemblyResolver = resolver }))
            using (var mod = ModuleDefinition.ReadModule(args[1]))
            {
                game = g;
                driver = mod.GetType("DinnVR.Driver");
                ReplaceBody("ScreenHelper", "Start", "ConfigureWindow");
                ReplaceBody("ScreenHelper", "ApplyScreenResolution", "ConfigureWindow");
                Swap("SaveData", "GetFilepath", "UnityEngine.Application::get_persistentDataPath", "SavePath");
                ReplaceBody("Resolution", "get_bufferW", "BufferWidth");
                ReplaceBody("Resolution", "get_bufferH", "BufferHeight");
                Swap("Monitor", "OnPreRender", "OneBit::RenderForMonitor", "Draw", true);
                Guard("Monitor","OnRenderImage","Mirror",Ldarg_0,Ldarg_2);
                Swap("RenderLayer", "Render", "UnityEngine.Camera::Render", "DrawLayer");
                Swap("RenderLayer", "GetViewProj", "UnityEngine.Matrix4x4::Perspective", "Perspective");
                Swap("OneBit", "Render", "UnityEngine.Time::get_realtimeSinceStartup", "RealTime");
                TrackEffects();
                // Preserve menu and portrait style decisions. Only the two world passes override this getter.
                var style = Find("OneBit", "get_defaultStyleId").Body.GetILProcessor();
                var first = style.Body.Instructions[0];
                style.InsertBefore(first, Instruction.Create(Call, Hook("InEye")));
                style.InsertBefore(first, Instruction.Create(Brfalse, first));
                style.InsertBefore(first, Instruction.Create(Ldc_I4_1)); // StyleId.Default, full eye resolution
                style.InsertBefore(first, Instruction.Create(Ret));
                Guard("MouseLook","Update","UseTrackedLook",Ldarg_0);
                var bob = Find("HeadMotion","SetOffset").Body.GetILProcessor();
                var entry = bob.Body.Instructions[0];
                bob.InsertBefore(entry, Instruction.Create(Ldarg_1));
                bob.InsertBefore(entry, Instruction.Create(Ldarg_2));
                bob.InsertBefore(entry, Instruction.Create(Call, Hook("FilterBob")));
                bob.InsertBefore(entry, Instruction.Create(Starg, bob.Body.Method.Parameters[1]));
                Swap("HeadMotion", "LateUpdate", "Player::UpdateMainCameraFrustumPlanes", "UpdateGaze", true);
                Guard("Awards","Give","InTest");
                Guard("Settings","Save","InTest");
                Guard("RInput","UpdateMousePosition","InTest");
                Guard("RInput","UpdateMousePosition","UpdateGamepadCursor");
                GameTestInputGuard();
                HookGamepad();
                if (g.AssemblyReferences.Any(r => r.Name == g.Assembly.Name.Name))
                    throw new InvalidOperationException("Unexpected self-reference");
                g.Write(args[2]);
                Console.WriteLine("Wove DinnVR into private game assembly.");
            }
        }
    }

    static void HookGamepad()
    {
        var map = new System.Collections.Generic.Dictionary<string, string>
        {
            { "System.Boolean Rewired.Player::GetButton(System.Int32)", "PlayerGetButton" },
            { "System.Boolean Rewired.Player::GetButtonDown(System.Int32)", "PlayerGetButtonDown" },
            { "System.Boolean Rewired.Player::GetButtonUp(System.Int32)", "PlayerGetButtonUp" },
            { "System.Boolean Rewired.Player::GetButtonRepeating(System.Int32)", "PlayerGetButtonRepeating" },
            { "System.Boolean Rewired.Player::GetNegativeButtonDown(System.Int32)", "PlayerGetNegativeButtonDown" },
            { "System.Single Rewired.Player::GetAxis(System.Int32)", "PlayerGetAxis" },
            { "System.Boolean Rewired.Player::GetAnyButton()", "PlayerGetAnyButton" },
            { "System.Boolean Rewired.Player::GetButtonDown(System.String)", "PlayerGetButtonDownName" },
            { "System.Boolean Rewired.Player::GetNegativeButtonDown(System.String)", "PlayerGetNegativeButtonDownName" },
            { "System.Single Rewired.Player::GetAxisRaw(System.String)", "PlayerGetAxisRawName" },
        };
        foreach (var typeName in new[] { "RInput", "Rewired.Integration.UnityUI.RewiredStandaloneInputModule", "CustomStandaloneInputModule" })
        {
            var t = game.GetType(typeName);
            if (t == null) continue;
            foreach (var m in t.Methods)
            {
                if (!m.HasBody) continue;
                foreach (var inst in m.Body.Instructions)
                {
                    if ((inst.OpCode == Call || inst.OpCode == Callvirt) && inst.Operand is MethodReference mr)
                    {
                        string hookName;
                        if (map.TryGetValue(mr.FullName, out hookName))
                        {
                            inst.OpCode = Call;
                            inst.Operand = Hook(hookName);
                        }
                    }
                }
            }
        }

        // Return false from RInput.get_mouseIsActive when native macOS gamepad is active,
        // so UI selection, sketch cursor, and FateEditor focus work in controller mode.
        var mouseActive = Find("RInput", "get_mouseIsActive").Body.GetILProcessor();
        var maStart = mouseActive.Body.Instructions[0];
        mouseActive.InsertBefore(maStart, Instruction.Create(Call, Hook("SuppressMouseActive")));
        mouseActive.InsertBefore(maStart, Instruction.Create(Brfalse, maStart));
        mouseActive.InsertBefore(maStart, Instruction.Create(Ldc_I4_0));
        mouseActive.InsertBefore(maStart, Instruction.Create(Ret));

        // Provide PlayStation button glyph names for ActionGlyph / menu prompts on macOS.
        var getActionName = Find("RInput", "GetActionName").Body.GetILProcessor();
        var ganStart = getActionName.Body.Instructions[0];
        var ganVar = new VariableDefinition(game.TypeSystem.String);
        getActionName.Body.Variables.Add(ganVar);
        getActionName.InsertBefore(ganStart, Instruction.Create(Ldarg_0));
        getActionName.InsertBefore(ganStart, Instruction.Create(Call, Hook("GamepadActionName")));
        getActionName.InsertBefore(ganStart, Instruction.Create(Stloc, ganVar));
        getActionName.InsertBefore(ganStart, Instruction.Create(Ldloc, ganVar));
        getActionName.InsertBefore(ganStart, Instruction.Create(Brfalse, ganStart));
        getActionName.InsertBefore(ganStart, Instruction.Create(Ldloc, ganVar));
        getActionName.InsertBefore(ganStart, Instruction.Create(Ret));

        var decoder = game.GetType("RInput").NestedTypes.Single(t => t.Name == "ActionDecoder");
        var actionIdField = decoder.Fields.Single(f => f.Name == "actionId");
        var decGetName = decoder.Methods.Single(m => m.Name == "get_name").Body.GetILProcessor();
        var decStart = decGetName.Body.Instructions[0];
        var decVar = new VariableDefinition(game.TypeSystem.String);
        decGetName.Body.Variables.Add(decVar);
        decGetName.InsertBefore(decStart, Instruction.Create(Ldarg_0));
        decGetName.InsertBefore(decStart, Instruction.Create(Ldfld, actionIdField));
        decGetName.InsertBefore(decStart, Instruction.Create(Call, Hook("GamepadActionName")));
        decGetName.InsertBefore(decStart, Instruction.Create(Stloc, decVar));
        decGetName.InsertBefore(decStart, Instruction.Create(Ldloc, decVar));
        decGetName.InsertBefore(decStart, Instruction.Create(Brfalse, decStart));
        decGetName.InsertBefore(decStart, Instruction.Create(Ldloc, decVar));
        decGetName.InsertBefore(decStart, Instruction.Create(Ret));
    }

    static void GameTestInputGuard()
    {
        // Keep normal gameplay input unchanged. The silent simulator test must not capture the desktop mouse.
        var il = Find("RInput","set_mode").Body.GetILProcessor();
        foreach (var inst in il.Body.Instructions.Where(i => i.Operand is MethodReference mr &&
            mr.DeclaringType.FullName == "UnityEngine.Cursor" && mr.Name == "set_lockState"))
            inst.Operand = Hook("SetCursorLock");
    }
}
