using System;
using System.Collections.Generic;
using MoonSharp.Interpreter;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // A sandboxed Lua script that adds ring tools and edits the model.
    public sealed class LuaPlugin
    {
        public const int k_MaxInstructions = 20000000;
        const float k_MinSizeMm = 0.5f;

        public struct Tool
        {
            public string Label;
            public string Icon;
            public DynValue Function;
        }

        readonly Script m_Script;
        readonly CadDocument m_Document;
        readonly Action<string> m_Say;
        readonly List<Tool> m_Tools = new List<Tool>();
        bool m_InTool;

        public string Id { get; }
        public string Name { get; private set; }
        public IReadOnlyList<Tool> Tools => m_Tools;

        LuaPlugin(string id, CadDocument document, Action<string> say)
        {
            Id = id;
            Name = id;
            m_Document = document;
            m_Say = say;
            m_Script = new Script(CoreModules.Preset_SoftSandbox);
            m_Script.Options.DebugPrint = text => Debug.Log($"[Plugin {Name}] {text}");
            Register();
        }

        // Runs the script once; it registers tools. Null on error.
        public static LuaPlugin Load(string id, string code, CadDocument document, Action<string> say, out string error)
        {
            var plugin = new LuaPlugin(id, document, say);
            try
            {
                plugin.Run(plugin.m_Script.LoadString(code, null, id));
                var name = plugin.m_Script.Globals.Get("name");
                if (name.Type == DataType.String && name.String.Trim().Length > 0)
                    plugin.Name = name.String.Trim();
                error = null;
                return plugin;
            }
            catch (InterpreterException e)
            {
                error = $"{id}: {e.DecoratedMessage ?? e.Message}";
                return null;
            }
        }

        // One undo step per click. False with a message on error.
        public bool RunTool(int index, out string error)
        {
            error = null;
            if (index < 0 || index >= m_Tools.Count)
                return false;
            m_Document.BeginChange();
            m_InTool = true;
            try
            {
                Run(m_Tools[index].Function);
                return true;
            }
            catch (InterpreterException e)
            {
                error = $"{Name}: {e.DecoratedMessage ?? e.Message}";
                return false;
            }
            finally
            {
                m_InTool = false;
                m_Document.EndChange();
            }
        }

        // Runs as a coroutine so runaway loops get stopped.
        void Run(DynValue function)
        {
            var co = m_Script.CreateCoroutine(function).Coroutine;
            co.AutoYieldCounter = k_MaxInstructions;
            co.Resume();
            if (co.State != CoroutineState.Dead)
                throw new ScriptRuntimeException("took too long and was stopped");
        }

        void Register()
        {
            var globals = m_Script.Globals;
            globals["tool"] = DynValue.NewCallback((_, args) =>
            {
                var label = args.AsType(0, "tool", DataType.String).String;
                var icon = args.Count > 2 ? args.AsType(1, "tool", DataType.String).String : "extension";
                var function = args.AsType(args.Count > 2 ? 2 : 1, "tool", DataType.Function);
                m_Tools.Add(new Tool { Label = label, Icon = icon, Function = function });
                return DynValue.Nil;
            });
            globals["say"] = DynValue.NewCallback((_, args) =>
            {
                m_Say?.Invoke(args[0].ToPrintString());
                return DynValue.Nil;
            });

            var cad = new Table(m_Script);
            cad["parts"] = DynValue.NewCallback((_, __) =>
            {
                var list = new Table(m_Script);
                foreach (var part in m_Document.Parts)
                    list.Append(PartTable(part));
                return DynValue.NewTable(list);
            });
            cad["selected"] = DynValue.NewCallback((_, __) =>
                m_Document.Selected == null ? DynValue.Nil : PartTable(m_Document.Selected));
            cad["add"] = DynValue.NewCallback((_, args) =>
            {
                CheckInTool();
                var fields = args.AsType(0, "cad.add", DataType.Table, true);
                var data = new PartData { shape = PartShape.Box, sizeMm = new Vector3(20f, 20f, 20f) };
                var hasColor = fields.IsNotNil() && fields.Table.Get("color").IsNotNil();
                if (fields.IsNotNil())
                    data = Apply(data, fields.Table);
                return PartTable(m_Document.AddPart(data, hasColor));
            });
            cad["set"] = DynValue.NewCallback((_, args) =>
            {
                CheckInTool();
                var part = Find(args[0], "cad.set");
                var fields = args.AsType(1, "cad.set", DataType.Table).Table;
                m_Document.Modify(part, d => Apply(d, fields));
                return PartTable(part);
            });
            cad["delete"] = DynValue.NewCallback((_, args) =>
            {
                CheckInTool();
                m_Document.Delete(Find(args[0], "cad.delete"));
                return DynValue.Nil;
            });
            cad["select"] = DynValue.NewCallback((_, args) =>
            {
                m_Document.Select(args[0].IsNil() ? null : Find(args[0], "cad.select"));
                return DynValue.Nil;
            });
            globals["cad"] = cad;
        }

        void CheckInTool()
        {
            if (!m_InTool)
                throw new ScriptRuntimeException("the model can only change inside a tool");
        }

        CadPart Find(DynValue value, string function)
        {
            var id = value.Type == DataType.Table ? value.Table.Get("id").CastToNumber() : value.CastToNumber();
            if (id.HasValue)
            {
                foreach (var part in m_Document.Parts)
                {
                    if (part.Data.id == (int)id.Value)
                        return part;
                }
            }
            throw new ScriptRuntimeException($"{function}: no such part");
        }

        DynValue PartTable(CadPart part)
        {
            var d = part.Data;
            var t = new Table(m_Script);
            t.Set("id", DynValue.NewNumber(d.id));
            t.Set("shape", DynValue.NewString(d.shape.ToString().ToLowerInvariant()));
            t.Set("x", DynValue.NewNumber(d.positionMm.x));
            t.Set("y", DynValue.NewNumber(d.positionMm.y));
            t.Set("z", DynValue.NewNumber(d.positionMm.z));
            t.Set("w", DynValue.NewNumber(d.sizeMm.x));
            t.Set("h", DynValue.NewNumber(d.sizeMm.y));
            t.Set("d", DynValue.NewNumber(d.sizeMm.z));
            t.Set("turn", DynValue.NewNumber(d.rotationDeg.y));
            t.Set("tilt", DynValue.NewNumber(d.rotationDeg.x));
            t.Set("color", DynValue.NewNumber(d.colorIndex));
            return DynValue.NewTable(t);
        }

        public static PartData Apply(PartData d, Table fields)
        {
            var shape = fields.Get("shape");
            if (shape.Type == DataType.String)
            {
                if (!Enum.TryParse(shape.String, true, out PartShape parsed) || !Enum.IsDefined(typeof(PartShape), parsed)
                    || parsed == PartShape.Extrusion)
                    throw new ScriptRuntimeException($"unknown shape '{shape.String}'");
                d.shape = parsed;
            }
            d.positionMm = new Vector3(Num(fields, "x", d.positionMm.x), Mathf.Max(0f, Num(fields, "y", d.positionMm.y)),
                Num(fields, "z", d.positionMm.z));
            d.sizeMm = new Vector3(Mathf.Max(k_MinSizeMm, Num(fields, "w", d.sizeMm.x)),
                Mathf.Max(k_MinSizeMm, Num(fields, "h", d.sizeMm.y)), Mathf.Max(k_MinSizeMm, Num(fields, "d", d.sizeMm.z)));
            d.rotationDeg = new Vector3(Num(fields, "tilt", d.rotationDeg.x), Num(fields, "turn", d.rotationDeg.y), d.rotationDeg.z);
            var count = CadPart.Palette.Length;
            d.colorIndex = (((int)Num(fields, "color", d.colorIndex)) % count + count) % count;
            return d;
        }

        static float Num(Table fields, string key, float fallback)
        {
            var value = fields.Get(key);
            if (value.IsNil())
                return fallback;
            var number = value.CastToNumber();
            if (!number.HasValue || double.IsNaN(number.Value) || double.IsInfinity(number.Value))
                throw new ScriptRuntimeException($"'{key}' must be a number");
            return (float)number.Value;
        }
    }
}
