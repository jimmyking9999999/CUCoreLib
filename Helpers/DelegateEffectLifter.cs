using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace CUCoreLib.Helpers
{
    /// <summary>
    /// Translates mod callbacks (item use, liquid drink, liquid limb use/apply/inject) into a data effect tree on a peer that has the mod, so
    /// multiplayer peers without the mod can replay them.
    /// 
    /// ...hopefully. ;P
    /// </summary>
    internal static class DelegateEffectLifter
    {
        private const int InstructionBudget = 20000;

        private static readonly Assembly GameAssembly = typeof(Body).Assembly;
        private static readonly OpCode[] OneByteOpCodes = new OpCode[0x100];
        private static readonly OpCode[] TwoByteOpCodes = new OpCode[0x100];
        private static readonly Dictionary<Delegate, JArray> LiftCache = new Dictionary<Delegate, JArray>();

        private static readonly Dictionary<string, Type> AssetTypes = new Dictionary<string, Type>
        {
            ["Sprite"] = typeof(Sprite),
            ["GameObject"] = typeof(GameObject),
            ["AudioClip"] = typeof(AudioClip)
        };

        private static readonly HashSet<string> MathFunctions = new HashSet<string>
        {
            // Deterministic, feel free to add more 
            "Clamp01", "Clamp", "Min", "Max", "Abs", "Round", "Floor", "Ceil", "Lerp", "Sqrt", "Pow", "Sign",
            "RoundToInt", "FloorToInt", "CeilToInt", "MoveTowards"
        };

        // !! Read me !! //

        /* 
        
        - Snapshot data comes from the host only, and we assume it is not trusted. As such,
        - Replay may only touch the game members below!! (which are what vanilla's own item/liquid callbacks use)

        - file writes, processes, assembly loading, reflection, networking, etc... should never be added.
        
        Similarly, a broad public game method rule is not safe (e.g. ConsoleScript.ExecuteCommand runs any console command).  
        */

        // `DeclaringType.Method(ParamType,...)` uses same type names
        private static readonly HashSet<string> AllowedMethods = new HashSet<string>(StringComparer.Ordinal)
        {
            "AmmoScript.UnloadRound()",
            "Antidepressants.TakeDose(Single)",
            "BatteryItem.DrainCharge(Single)",
            "Body.Attack(AttackInfo,Int32)",
            "Body.Burp()",
            "Body.Drink(Single)",
            "Body.Eat(Single,Single)",
            "Body.Eat(Single,Single,Int32)",
            "Body.get_totalHappiness()",
            "Body.Scream()",
            "GrapplingHook.Use(Body)",
            "Limb.SetDisinfect(Single)",
            "NonDescriptCan.Eat(Body)",
            "PlushScript.Squeak()",
            "Talker.EatBad()",
            "Talker.EatGood()",
            "Talker.EatMediocre()",
            "Talker.RefuseEat()",
            "Talker.Talk(String,Limb,Boolean,Boolean)",
            "Vomiter.Vomit()",
            "WaterContainerItem.Drink(Body,Single,String)",
            "WaterContainerItem.HasLiquid(String)"
        };

        // Components that may be added to the body/item/limb
        private static readonly HashSet<string> AllowedAddComponents = new HashSet<string>(StringComparer.Ordinal)
        {
            "Painkillers", "SleepingPills", "Antidepressants"
        };

        // Components that may be looked up 
        // Code will still need to be route though allowedmethods
        private static readonly HashSet<string> AllowedGetComponents = new HashSet<string>(StringComparer.Ordinal)
        {
            "AmmoScript", "CustomItemBehaviour", "GeigerCounterAudio", "GrapplingHook", "GunScript", "NonDescriptCan",
            "PlushScript", "SpriteRenderer", "WaterContainerItem", "Painkillers", "SleepingPills", "Antidepressants"
        };

        // Object-typed fields for paths
        private static readonly HashSet<string> AllowedFieldHops = new HashSet<string>(StringComparer.Ordinal)
        {
            "Body.talker", "Body.limbs", "Body.vomiter", "Limb.body", "Item.battery"
        };

        // Game data classes that may be constructed and filled with certain fields
        private static readonly HashSet<string> AllowedDataObjects = new HashSet<string>(StringComparer.Ordinal)
        {
            "AttackInfo"
        };

        // Anim assets that can get instantiated
        private static readonly HashSet<string> AllowedPrefabs = new HashSet<string>(StringComparer.Ordinal)
        {
            "SwingAnim", "LaserAnim", "ClawAnim"
        };

        private static bool IsAllowedAsset(string path, Type type)
        {
            return type != typeof(GameObject) || AllowedPrefabs.Contains(path);
        }

        private static string MethodKey(string declaringType, string name, IEnumerable<string> signature)
        {
            return declaringType + "." + name + "(" + string.Join(",", signature) + ")";
        }

        static DelegateEffectLifter()
        {
            foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!(field.GetValue(null) is OpCode op)) continue;
                var value = (ushort)op.Value;
                if (op.Size == 1) OneByteOpCodes[value] = op;
                else TwoByteOpCodes[value & 0xff] = op;
            }
        }

        // Effect lift
        internal static JArray TryLift(Delegate callback)
        {
            if (callback == null) return null;
            if (LiftCache.TryGetValue(callback, out var cached)) return cached;

            JArray result = null;
            try
            {
                result = Lift(callback, out var reason);
                /*if (result == null)
                    CUCoreLibPlugin.Log?.LogDebug("CUCoreLib effect lift skipped " + callback.Method.DeclaringType +
                                                  "." + callback.Method.Name + ": " + reason);*/
            }
            catch //(Exception e)
            {
                // CUCoreLibPlugin.Log?.LogDebug("CUCoreLib effect lift failed " + callback.Method.Name + ": " + e.Message);
            }

            LiftCache[callback] = result;
            return result;
        }

        internal static ItemInfo.Use BuildItemAction(JArray effects)
        {
            return (body, item) => Replay.Run(effects, new Replay.Context(body, item, 0f));
        }

        internal static LiquidType.OnDrink BuildDrinkAction(JArray effects)
        {
            return (ml, body) => Replay.Run(effects, new Replay.Context(body, null, ml));
        }

        internal static LiquidType.OnHealthUse BuildLimbAction(JArray effects)
        {
            return (ml, limb) => Replay.Run(effects,
                new Replay.Context(limb != null ? limb.body : null, null, ml) { Limb = limb });
        }

        private static JArray Lift(Delegate callback, out string reason)
        {
            var lifter = new Lifter();
            var method = callback.Method;
            if (method.IsStatic && callback.Target != null)
            {
                reason = "closed static delegate";
                return null;
            }

            var parameters = method.GetParameters();
            var args = new Node[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                var type = parameters[i].ParameterType;
                if (type == typeof(Body)) args[i] = Node.Ref("body");
                else if (type == typeof(Item)) args[i] = Node.Ref("item");
                else if (type == typeof(Limb)) args[i] = Node.Ref("limb");
                else if (type == typeof(float)) args[i] = Node.Num(new JObject { ["arg"] = "amount" });
                else
                {
                    reason = "unsupported parameter " + type.Name;
                    return null;
                }
            }

            var self = method.IsStatic ? null : Node.RealObject(callback.Target);
            var effects = lifter.Execute(method, self, args);
            reason = lifter.Failure;
            if (effects == null) return null;
            if (effects.Count == 0)
            {
                reason = "no effects";
                return null;
            }

            return effects;
        }

        private static bool IsGameType(Type type)
        {
            return type != null && type.Assembly == GameAssembly;
        }

        private static bool IsGameComponent(Type type)
        {
            return IsGameType(type) && typeof(Component).IsAssignableFrom(type);
        }

        private static bool IsNumeric(Type type)
        {
            return type == typeof(float) || type == typeof(int) || type == typeof(bool) || type == typeof(double) ||
                   (type != null && type.IsEnum && IsGameType(type));
        }

        private static bool IsCompilerGenerated(Type type)
        {
            return type != null && type.Name.Contains("<>");
        }

        private static bool IsDataObjectType(Type type)
        {
            return IsGameType(type) && AllowedDataObjects.Contains(type.Name) && type.IsClass && !type.IsAbstract &&
                   !typeof(Object).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) != null;
        }


        private sealed class Node
        {
            // num, str, null, ref, pos, go, arr, real, closure, dataobj, strarr, asset, coutils, fnptr, action, discard
            public string Kind;
            public JToken Json;
            public string Path;
            public object Real;
            public Type Type;
            public MethodInfo Method;
            public Node Target;
            public Dictionary<FieldInfo, Node> Fields;
            public List<Node> Items;

            public static Node Num(JToken json) => new Node { Kind = "num", Json = json };
            public static Node Const(float value) => Num(new JObject { ["c"] = value });
            public static Node Str(string value) => new Node { Kind = "str", Json = new JObject { ["s"] = value } };
            public static Node Null() => new Node { Kind = "null", Json = new JObject { ["null"] = true } };
            public static Node Ref(string path) => new Node { Kind = "ref", Path = path, Json = new JObject { ["ref"] = path } };
            public static Node RealObject(object value) => new Node { Kind = "real", Real = value };
            public bool IsMutable => Fields != null || Items != null;
        }

        private sealed class State
        {
            public List<Node> Stack = new List<Node>();
            public Dictionary<int, Node> Locals = new Dictionary<int, Node>();

            public State Clone()
            {
                var memo = new Dictionary<Node, Node>();
                return new State
                {
                    Stack = Stack.Select(n => CloneNode(n, memo)).ToList(),
                    Locals = Locals.ToDictionary(p => p.Key, p => CloneNode(p.Value, memo))
                };
            }

            public static Node CloneNode(Node node, Dictionary<Node, Node> memo)
            {
                if (node == null || !node.IsMutable) return node;
                if (memo.TryGetValue(node, out var existing)) return existing;
                var copy = new Node
                {
                    Kind = node.Kind, Json = node.Json, Path = node.Path, Real = node.Real, Type = node.Type,
                    Method = node.Method, Target = node.Target
                };
                memo[node] = copy;
                if (node.Fields != null)
                    copy.Fields = node.Fields.ToDictionary(p => p.Key, p => CloneNode(p.Value, memo));
                if (node.Items != null) copy.Items = node.Items.Select(n => CloneNode(n, memo)).ToList();
                return copy;
            }

            public void Push(Node node) => Stack.Add(node);

            public Node Pop()
            {
                if (Stack.Count == 0) return null;
                var node = Stack[Stack.Count - 1];
                Stack.RemoveAt(Stack.Count - 1);
                return node;
            }

            public Node Peek() => Stack.Count == 0 ? null : Stack[Stack.Count - 1];
        }

        private sealed class Instruction
        {
            public int Offset;
            public OpCode Op;
            public long Operand;
            public double Real;
            public int Next;
        }

        private sealed class MethodCode
        {
            public MethodInfo Method;
            public Module Module;
            public Type[] TypeArgs;
            public Type[] MethodArgs;
            public List<Instruction> Instructions = new List<Instruction>();
            public Dictionary<int, int> IndexByOffset = new Dictionary<int, int>();
        }

        private sealed class Lifter
        {
            private readonly Dictionary<MethodInfo, MethodCode> codeCache = new Dictionary<MethodInfo, MethodCode>();
            private int budget = InstructionBudget;
            private int tmpCounter;

            public string Failure;

            public JArray Execute(MethodInfo method, Node self, Node[] args)
            {
                var code = Decode(method);
                if (code == null) return null;
                return Run(code, self, args, 0, new State());
            }

            private JArray Fail(string reason)
            {
                if (Failure == null) Failure = reason;
                return null;
            }

            private string NextTmp() => "t" + tmpCounter++;

            private MethodCode Decode(MethodInfo method)
            {
                if (codeCache.TryGetValue(method, out var cached)) return cached;

                var il = method.GetMethodBody()?.GetILAsByteArray();
                if (il == null)
                {
                    Fail("no IL body");
                    return null;
                }

                var code = new MethodCode
                {
                    Method = method,
                    Module = method.Module,
                    TypeArgs = method.DeclaringType != null && method.DeclaringType.IsGenericType
                        ? method.DeclaringType.GetGenericArguments()
                        : null,
                    MethodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null
                };

                var pos = 0;
                while (pos < il.Length)
                {
                    var instruction = new Instruction { Offset = pos };
                    int b = il[pos++];
                    instruction.Op = b == 0xFE ? TwoByteOpCodes[il[pos++]] : OneByteOpCodes[b];
                    switch (instruction.Op.OperandType)
                    {
                        case OperandType.InlineNone:
                            break;
                        case OperandType.ShortInlineBrTarget:
                        case OperandType.ShortInlineI:
                            instruction.Operand = (sbyte)il[pos];
                            pos += 1;
                            break;
                        case OperandType.ShortInlineVar:
                            instruction.Operand = il[pos];
                            pos += 1;
                            break;
                        case OperandType.InlineVar:
                            instruction.Operand = BitConverter.ToUInt16(il, pos);
                            pos += 2;
                            break;
                        case OperandType.ShortInlineR:
                            instruction.Real = BitConverter.ToSingle(il, pos);
                            pos += 4;
                            break;
                        case OperandType.InlineR:
                            instruction.Real = BitConverter.ToDouble(il, pos);
                            pos += 8;
                            break;
                        case OperandType.InlineI8:
                            instruction.Operand = BitConverter.ToInt64(il, pos);
                            pos += 8;
                            break;
                        case OperandType.InlineSwitch:
                            Fail("switch");
                            return null;
                        default:
                            instruction.Operand = BitConverter.ToInt32(il, pos);
                            pos += 4;
                            break;
                    }

                    instruction.Next = pos;
                    code.IndexByOffset[instruction.Offset] = code.Instructions.Count;
                    code.Instructions.Add(instruction);
                }

                codeCache[method] = code;
                return code;
            }

            private JArray Run(MethodCode code, Node self, Node[] args, int index, State state)
            {
                var effects = new JArray();
                var method = code.Method;

                while (true)
                {
                    if (--budget < 0) return Fail("too complex");
                    if (index >= code.Instructions.Count) return Fail("fell off (of method end)");

                    var ins = code.Instructions[index];
                    var name = ins.Op.Name ?? "?";
                    var next = index + 1;

                    switch (name)
                    {
                        case "nop":
                            break;

                        case "ret":
                            if (method.ReturnType != typeof(void) || state.Stack.Count != 0)
                                return Fail("non-void return");
                            return effects;

                        //  args / constants / locals
                        case "ldarg.0":
                        case "ldarg.1":
                        case "ldarg.2":
                        case "ldarg.3":
                        case "ldarg.s":
                        case "ldarg":
                        {
                            var argIndex = name.Length == 7 && char.IsDigit(name[6]) ? name[6] - '0' : (int)ins.Operand;
                            if (!method.IsStatic)
                            {
                                if (argIndex == 0)
                                {
                                    if (self == null) return Fail("missing this");
                                    state.Push(self);
                                    break;
                                }

                                argIndex--;
                            }

                            if (argIndex < 0 || argIndex >= args.Length) return Fail("bad args");
                            state.Push(args[argIndex]);
                            break;
                        }


                        case "ldc.r4":
                        case "ldc.r8":
                            state.Push(Node.Const((float)ins.Real));
                            break;

                        case "ldc.i4":
                        case "ldc.i4.s":
                        case "ldc.i8":
                            state.Push(Node.Const(ins.Operand));
                            break;

                        case "ldc.i4.m1":
                            state.Push(Node.Const(-1f));
                            break;

                        case "ldc.i4.0":
                        case "ldc.i4.1":
                        case "ldc.i4.2":
                        case "ldc.i4.3":
                        case "ldc.i4.4":
                        case "ldc.i4.5":
                        case "ldc.i4.6":
                        case "ldc.i4.7":
                        case "ldc.i4.8":
                            state.Push(Node.Const(name[7] - '0'));
                            break;

                        case "ldstr":
                            state.Push(Node.Str(code.Module.ResolveString((int)ins.Operand)));
                            break;

                        case "ldnull":
                            state.Push(Node.Null());
                            break;

                        case "dup":
                            if (state.Peek() == null) return Fail("stack underflow");
                            state.Push(state.Peek());
                            break;

                        case "pop":
                            if (state.Pop() == null) return Fail("stack underflow");
                            break;

                        case "stloc.0":
                        case "stloc.1":
                        case "stloc.2":
                        case "stloc.3":
                        case "stloc.s":
                        case "stloc":
                        {
                            var value = state.Pop();
                            if (value == null) return Fail("stack underflow");
                            var slot = name.Length == 7 && char.IsDigit(name[6]) ? name[6] - '0' : (int)ins.Operand;
                            state.Locals[slot] = Freeze(value, effects);
                            break;
                        }

                        case "ldloc.0":
                        case "ldloc.1":
                        case "ldloc.2":
                        case "ldloc.3":
                        case "ldloc.s":
                        case "ldloc":
                        {
                            var slot = name.Length == 7 && char.IsDigit(name[6]) ? name[6] - '0' : (int)ins.Operand;
                            if (!state.Locals.TryGetValue(slot, out var local)) return Fail("uninitialized local");
                            state.Push(local);
                            break;
                        }


                        case "add":
                        case "sub":
                        case "mul":
                        case "div":
                        case "rem":
                        case "div.un":
                        case "rem.un":
                        {
                            var right = state.Pop();
                            var left = state.Pop();
                            if (left?.Kind != "num" || right?.Kind != "num") return Fail("arithmetic on non-number");
                            state.Push(Node.Num(new JObject
                                { ["op"] = name.Replace(".un", string.Empty), ["a"] = left.Json, ["b"] = right.Json }));
                            break;
                        }

                        case "neg":
                        {
                            var value = state.Pop();
                            if (value?.Kind != "num") return Fail("neg on non-number");
                            state.Push(Node.Num(new JObject { ["op"] = "neg", ["a"] = value.Json }));
                            break;
                        }

                        case "conv.r4":
                        case "conv.r8":
                        case "conv.r.un":
                            if (state.Peek()?.Kind != "num") return Fail("conversion of non-number");
                            break;
                        case "conv.i4":
                        case "conv.i":
                        case "conv.i8":
                        case "conv.u4":
                        case "conv.i2":
                        case "conv.u1":
                        case "conv.i1":
                        case "conv.u2":
                        {
                            var value = state.Pop();
                            if (value?.Kind != "num") return Fail("conversion of non-number");
                            state.Push(Node.Num(new JObject { ["op"] = "trunc", ["a"] = value.Json }));
                            break;
                        }

                        case "ceq":
                        case "cgt":
                        case "cgt.un":
                        case "clt":
                        case "clt.un":
                        {
                            var right = state.Pop();
                            var left = state.Pop();
                            var cmp = Compare(name.StartsWith("ceq") ? "eq" : name.StartsWith("cgt") ? "gt" : "lt", left, right);
                            if (cmp == null) return Fail("unsupported comparison");
                            state.Push(cmp);
                            break;
                        }

                        // flow control
                        case "br":
                        case "br.s":
                        {
                            var target = BranchTarget(code, ins);
                            if (target < 0) return Fail("loop or bad branch");
                            next = target;
                            break;
                        }

                        case "brtrue":
                        case "brtrue.s":
                        case "brfalse":
                        case "brfalse.s":
                        case "beq":
                        case "beq.s":
                        case "bne.un":
                        case "bne.un.s":
                        case "bge":
                        case "bge.s":
                        case "bge.un":
                        case "bge.un.s":
                        case "bgt":
                        case "bgt.s":
                        case "bgt.un":
                        case "bgt.un.s":
                        case "ble":
                        case "ble.s":
                        case "ble.un":
                        case "ble.un.s":
                        case "blt":
                        case "blt.s":
                        case "blt.un":
                        case "blt.un.s":
                        {
                            Node condition;
                            if (name.StartsWith("brtrue") || name.StartsWith("brfalse"))
                            {
                                condition = Truthy(state.Pop());
                                if (condition != null && name.StartsWith("brfalse")) condition = Not(condition);
                            }
                            else
                            {
                                var right = state.Pop();
                                var left = state.Pop();
                                var op = name.Substring(1, 2);
                                condition = Compare(op == "ne" ? "ne" : op, left, right);
                            }

                            if (condition == null) return Fail("unsupported branch condition");
                            var target = BranchTarget(code, ins);
                            if (target < 0) return Fail("loop or bad branch");

                            var constant = ConstantValue(condition);
                            if (constant.HasValue)
                            {
                                if (constant.Value != 0f) next = target;
                                break;
                            }

                            var taken = Run(code, self, args, target, state.Clone());
                            if (taken == null) return null;
                            var fallthrough = Run(code, self, args, next, state);
                            if (fallthrough == null) return null;
                            effects.Add(new JObject { ["if"] = condition.Json, ["then"] = taken, ["else"] = fallthrough });
                            return effects;
                        }

                        // fields
                        case "ldfld":
                        {
                            var field = code.Module.ResolveField((int)ins.Operand, code.TypeArgs, code.MethodArgs);
                            var loaded = LoadField(state.Pop(), field);
                            if (loaded == null) return Fail("unsupported field read " + field.DeclaringType?.Name + "." + field.Name);
                            state.Push(loaded);
                            break;
                        }
                        case "stfld":
                        {
                            var field = code.Module.ResolveField((int)ins.Operand, code.TypeArgs, code.MethodArgs);
                            var value = state.Pop();
                            var target = state.Pop();
                            if (!StoreField(target, field, value, effects))
                                return Fail("unsupported field write " + field.DeclaringType?.Name + "." + field.Name);
                            break;
                        }
                        case "ldsfld":
                        {
                            var field = code.Module.ResolveField((int)ins.Operand, code.TypeArgs, code.MethodArgs);
                            if (!IsCompilerGenerated(field.DeclaringType)) return Fail("static field " + field.Name);
                            // <>9 -> lambda singleton
                            state.Push(field.Name == "<>9" ? Node.RealObject(field.GetValue(null)) : Node.Null());
                            break;
                        }

                        case "stsfld":
                        {
                            var field = code.Module.ResolveField((int)ins.Operand, code.TypeArgs, code.MethodArgs);
                            if (!IsCompilerGenerated(field.DeclaringType) || state.Pop() == null)
                                return Fail("static field write " + field.Name);
                            break;
                        }

                        // arrays
                        case "newarr":
                        {
                            var type = code.Module.ResolveType((int)ins.Operand, code.TypeArgs, code.MethodArgs);
                            var size = ConstantValue(state.Pop());
                            if (type != typeof(string) || !size.HasValue || size.Value < 0 || size.Value > 64)
                                return Fail("unsupported array");
                            state.Push(new Node
                            {
                                Kind = "strarr",
                                Items = Enumerable.Range(0, (int)size.Value).Select(_ => Node.Null()).ToList()
                            });
                            break;
                        }

                        case "stelem.ref":
                        case "stelem":
                        {
                            var value = state.Pop();
                            var slot = ConstantValue(state.Pop());
                            var array = state.Pop();
                            if (array?.Kind != "strarr" || !slot.HasValue || slot.Value < 0 || slot.Value >= array.Items.Count ||
                                (value?.Kind != "str" && value?.Kind != "null"))
                                return Fail("unsupported array write");
                            array.Items[(int)slot.Value] = value;
                            break;
                        }

                        case "ldelem.ref":
                        case "ldelem":
                        {
                            var slot = ConstantValue(state.Pop());
                            var array = state.Pop();
                            if (array?.Kind != "arr" || !slot.HasValue || slot.Value < 0)
                                return Fail("unsupported array read");
                            state.Push(Node.Ref(array.Path + "[" + (int)slot.Value + "]"));
                            break;
                        }

                       
                        case "newobj":
                        {
                            var ctor = code.Module.ResolveMethod((int)ins.Operand, code.TypeArgs, code.MethodArgs) as ConstructorInfo;
                            if (!NewObject(ctor, state)) return Fail("unsupported newobj " + ctor?.DeclaringType?.Name);
                            break;
                        }

                        case "ldftn":
                        {
                            var fn = code.Module.ResolveMethod((int)ins.Operand, code.TypeArgs, code.MethodArgs) as MethodInfo;
                            if (fn == null || !IsCompilerGenerated(fn.DeclaringType) && !fn.Name.Contains("<"))
                                return Fail("unsupported function pointer");
                            state.Push(new Node { Kind = "fnptr", Method = fn });
                            break;
                        }

                        case "call":
                        case "callvirt":
                        {
                            var called = code.Module.ResolveMethod((int)ins.Operand, code.TypeArgs, code.MethodArgs) as MethodInfo;
                            if (called == null) return Fail("unsupported call");
                            var reason = LiftCall(called, state, effects);
                            if (reason != null) return Fail(reason);
                            break;
                        }

                        default:
                            return Fail("unsupported opcode " + name + DescribeOperand(ins, code));
                    }

                    index = next;
                }
            }

            private static int BranchTarget(MethodCode code, Instruction ins)
            {
                var offset = ins.Next + (int)ins.Operand;
                if (offset <= ins.Offset) return -1; // backward jump = loop
                return code.IndexByOffset.TryGetValue(offset, out var target) ? target : -1;
            }

            private static string DescribeOperand(Instruction ins, MethodCode code)
            {
                try
                {
                    switch (ins.Op.OperandType)
                    {
                        case OperandType.InlineMethod:
                            var m = code.Module.ResolveMethod((int)ins.Operand, code.TypeArgs, code.MethodArgs);
                            return " " + m.DeclaringType?.Name + "." + m.Name;
                        case OperandType.InlineField:
                            var f = code.Module.ResolveField((int)ins.Operand, code.TypeArgs, code.MethodArgs);
                            return " " + f.DeclaringType?.Name + "." + f.Name;
                        case OperandType.InlineType:
                        case OperandType.InlineTok:
                            return " " + code.Module.ResolveType((int)ins.Operand, code.TypeArgs, code.MethodArgs).Name;
                    }
                }
                catch
                {
                }

                return string.Empty;
            }

            // Match eval order for c#
            private Node Freeze(Node value, JArray effects)
            {
                if (value.Kind != "num" || IsPure(value.Json)) return value;
                var tmp = NextTmp();
                effects.Add(new JObject { ["let"] = tmp, ["value"] = value.Json });
                return Node.Num(new JObject { ["tmp"] = tmp });
            }

            private static bool IsPure(JToken json)
            {
                if (!(json is JObject node)) return true;
                if (node["get"] != null || node["exists"] != null || node["timedLeft"] != null) return false;
                foreach (var property in node.Properties())
                    if (property.Value is JObject child && !IsPure(child)) return false;
                    else if (property.Value is JArray list && list.Any(item => !IsPure(item))) return false;
                return true;
            }

            private static float? ConstantValue(Node node)
            {
                if (node == null) return null;
                if (node.Kind == "null") return 0f;
                if (node.Kind == "num" && node.Json is JObject json && json["c"] != null && json.Count == 1)
                    return json.Value<float>("c");
                return null;
            }

            private static Node Not(Node condition)
            {
                var constant = ConstantValue(condition);
                if (constant.HasValue) return Node.Const(constant.Value != 0f ? 0f : 1f);
                return Node.Num(new JObject { ["not"] = condition.Json });
            }

            private static Node Truthy(Node value)
            {
                if (value == null) return null;
                switch (value.Kind)
                {
                    case "num":
                        return Node.Num(new JObject { ["cmp"] = "ne", ["a"] = value.Json, ["b"] = new JObject { ["c"] = 0f } });
                    case "null":
                        return Node.Const(0f);
                    case "ref":
                        return Node.Num(new JObject { ["exists"] = value.Path });
                    case "str":
                    case "real":
                    case "closure":
                    case "dataobj":
                    case "strarr":
                    case "action":
                    case "coutils":
                        return Node.Const(1f);
                    default:
                        return null;
                }
            }

            private static Node Compare(string op, Node left, Node right)
            {
                if (left == null || right == null) return null;
                if (left.Kind == "num" && right.Kind == "num")
                    return Node.Num(new JObject { ["cmp"] = op, ["a"] = left.Json, ["b"] = right.Json });

                // `if (x != null)` or likewise
                if (op == "eq" || op == "ne" || op == "gt")
                {
                    var other = left.Kind == "null" ? right : right.Kind == "null" ? left : null;
                    if (other != null)
                    {
                        var truthy = Truthy(other);
                        if (truthy == null) return null;
                        return op == "eq" ? Not(truthy) : truthy;
                    }
                }

                return null;
            }

            private Node LoadField(Node target, FieldInfo field)
            {
                if (target == null || field == null || field.IsStatic) return null;

                switch (target.Kind)
                {
                    case "real":
                    {
                        if (target.Real == null || !field.DeclaringType.IsInstanceOfType(target.Real)) return null;
                        var value = field.GetValue(target.Real);
                        switch (value)
                        {
                            case null:
                                return Node.Null();
                            case float f:
                                return Node.Const(f);
                            case double d:
                                return Node.Const((float)d);
                            case int i:
                                return Node.Const(i);
                            case bool flag:
                                return Node.Const(flag ? 1f : 0f);
                            case string s:
                                return Node.Str(s);
                            case Enum e when IsGameType(e.GetType()):
                                return Node.Const(Convert.ToInt32(e));
                        }

                        if (IsCompilerGenerated(value.GetType())) return Node.RealObject(value);
                        return null;
                    }
                    case "closure":
                    case "dataobj":
                        return target.Fields.TryGetValue(field, out var stored) ? stored : null;
                    case "ref":
                    {
                        if (!field.IsPublic || !IsGameType(field.DeclaringType)) return null;
                        var type = field.FieldType;
                        if (IsNumeric(type))
                            return Node.Num(new JObject { ["get"] = field.Name, ["on"] = target.Path });
                        if (!AllowedFieldHops.Contains(field.DeclaringType.Name + "." + field.Name)) return null;
                        if (IsGameComponent(type)) return Node.Ref(target.Path + "." + field.Name);
                        if (type.IsArray && IsGameComponent(type.GetElementType()))
                            return new Node { Kind = "arr", Path = target.Path + "." + field.Name };
                        return null;
                    }
                    default:
                        return null;
                }
            }

            private bool StoreField(Node target, FieldInfo field, Node value, JArray effects)
            {
                if (target == null || value == null || field == null || field.IsStatic) return false;

                switch (target.Kind)
                {
                    case "closure":
                        target.Fields[field] = Freeze(value, effects);
                        return true;
                    case "dataobj":
                        if (value.Kind != "num" && value.Kind != "str" && value.Kind != "null" &&
                            value.Kind != "strarr" && value.Kind != "asset") return false;
                        target.Fields[field] = value;
                        return true;
                    case "ref":
                        if (value.Kind != "num" || !field.IsPublic || field.IsInitOnly ||
                            !IsGameType(field.DeclaringType) || !IsNumeric(field.FieldType)) return false;
                        effects.Add(new JObject { ["set"] = field.Name, ["on"] = target.Path, ["value"] = value.Json });
                        return true;
                    default:
                        return false;
                }
            }

            private static bool NewObject(ConstructorInfo ctor, State state)
            {
                if (ctor == null) return false;
                var type = ctor.DeclaringType;
                var parameters = ctor.GetParameters();

                if (IsCompilerGenerated(type) && parameters.Length == 0)
                {
                    state.Push(new Node { Kind = "closure", Type = type, Fields = new Dictionary<FieldInfo, Node>() });
                    return true;
                }

                if (typeof(Delegate).IsAssignableFrom(type) && parameters.Length == 2)
                {
                    var fn = state.Pop();
                    var target = state.Pop();
                    if (fn?.Kind != "fnptr" || target == null) return false;
                    state.Push(new Node { Kind = "action", Method = fn.Method, Target = target, Type = type });
                    return true;
                }

                if (IsDataObjectType(type) && parameters.Length == 0)
                {
                    state.Push(new Node { Kind = "dataobj", Type = type, Fields = new Dictionary<FieldInfo, Node>() });
                    return true;
                }

                return false;
            }

            private string LiftCall(MethodInfo called, State state, JArray effects)
            {
                var parameters = called.GetParameters();
                if (state.Stack.Count < parameters.Length + (called.IsStatic ? 0 : 1)) return "stack underflow";

                var args = new Node[parameters.Length];
                for (var i = parameters.Length - 1; i >= 0; i--) args[i] = state.Pop();
                var receiver = called.IsStatic ? null : state.Pop();
                var declaring = called.DeclaringType;
                var name = called.Name;

                if (receiver?.Kind == "ref" && declaring == typeof(Component) && name == "get_transform")
                {
                    state.Push(new Node { Kind = "transform", Path = receiver.Path });
                    return null;
                }

                if (receiver?.Kind == "transform" && declaring == typeof(Transform) && name == "get_position")
                {
                    state.Push(new Node { Kind = "pos", Path = receiver.Path, Json = new JObject { ["pos"] = receiver.Path } });
                    return null;
                }

                if (declaring == typeof(Vector2) && name == "op_Implicit" && args.Length == 1 && args[0]?.Kind == "pos")
                {
                    state.Push(args[0]);
                    return null;
                }

                if (receiver?.Kind == "ref" && declaring == typeof(Component) && name == "get_gameObject")
                {
                    state.Push(new Node { Kind = "go", Path = receiver.Path });
                    return null;
                }

                if (called.IsGenericMethod && (name == "GetComponent" || name == "GetOrAddComponent"))
                {
                    var componentType = called.GetGenericArguments()[0];
                    var source = called.IsStatic ? args.FirstOrDefault() : receiver;
                    var add = name == "GetOrAddComponent";
                    if (source != null && (source.Kind == "ref" || source.Kind == "go") &&
                        (IsGameComponent(componentType) || (!add && componentType == typeof(SpriteRenderer))) &&
                        (add ? AllowedAddComponents : AllowedGetComponents).Contains(componentType.Name))
                    {
                        state.Push(Node.Ref(source.Path + (add ? "+" : ":") + componentType.Name));
                        return null;
                    }

                    return "component " + componentType.Name;
                }

                if (declaring == typeof(Object) && (name == "op_Implicit" || name == "op_Equality" || name == "op_Inequality"))
                {
                    Node condition;
                    if (name == "op_Implicit") condition = Truthy(args[0]);
                    else condition = Compare(name == "op_Equality" ? "eq" : "ne", args[0], args[1]);
                    if (condition == null) return "unsupported Unity null check";
                    state.Push(condition);
                    return null;
                }

                if (declaring == typeof(Resources) && name == "Load" && called.IsGenericMethod && args.Length == 1 &&
                    args[0]?.Kind == "str" && AssetTypes.ContainsKey(called.GetGenericArguments()[0].Name) &&
                    IsAllowedAsset((string)args[0].Json["s"], called.GetGenericArguments()[0]))
                {
                    state.Push(new Node
                    {
                        Kind = "asset",
                        Json = new JObject { ["asset"] = args[0].Json["s"], ["type"] = called.GetGenericArguments()[0].Name }
                    });
                    return null;
                }

                if (declaring == typeof(CoUtils) && name == "get_instance")
                {
                    state.Push(new Node { Kind = "coutils" });
                    return null;
                }

                if (receiver?.Kind == "coutils" && name == "DurationOf" && args.Length == 1 && args[0]?.Kind == "str")
                {
                    state.Push(Node.Num(new JObject { ["timedLeft"] = args[0].Json["s"] }));
                    return null;
                }

                // mathf
                if (declaring == typeof(Mathf) && MathFunctions.Contains(name) && args.All(a => a?.Kind == "num"))
                {
                    state.Push(Node.Num(new JObject { ["fn"] = name, ["args"] = new JArray(args.Select(a => a.Json)) }));
                    return null;
                }

                if (declaring == typeof(Random) && (name == "get_value" || name == "Range") && args.All(a => a?.Kind == "num"))
                {
                    var tmp = NextTmp();
                    var kind = name == "get_value" ? "value" : called.ReturnType == typeof(int) ? "irange" : "range";
                    effects.Add(new JObject { ["rand"] = kind, ["args"] = new JArray(args.Select(a => a.Json)), ["store"] = tmp });
                    state.Push(Node.Num(new JObject { ["tmp"] = tmp }));
                    return null;
                }

                if (declaring == typeof(Sound) && name == "Play" && args.Length >= 2 && args[0]?.Kind == "str" &&
                    args[1]?.Kind == "pos")
                {
                    var rest = new JArray();
                    for (var i = 2; i < args.Length; i++)
                    {
                        if (args[i]?.Kind == "num") rest.Add(args[i].Json);
                        else if (args[i]?.Kind == "null") rest.Add(new JObject { ["null"] = true });
                        else return "unsupported Sound.Play argument";
                    }

                    effects.Add(new JObject { ["sound"] = args[0].Json["s"], ["at"] = args[1].Path, ["args"] = rest });
                    if (called.ReturnType != typeof(void)) state.Push(new Node { Kind = "discard" });
                    return null;
                }

                if (receiver?.Kind == "ref" && declaring == typeof(SpriteRenderer) && name == "set_sprite" &&
                    args[0]?.Kind == "asset")
                {
                    effects.Add(new JObject { ["sprite"] = args[0].Json, ["on"] = receiver.Path });
                    return null;
                }

                if (declaring == typeof(Object) && name == "Destroy" && args.Length == 1 && args[0]?.Kind == "go" &&
                    args[0].Path == "item")
                {
                    effects.Add(new JObject { ["destroy"] = "item" });
                    return null;
                }

                if (receiver?.Kind == "coutils" && name == "DoTimedOp" && args.Length == 3 && args[0]?.Kind == "str" &&
                    args[1]?.Kind == "action" && args[2]?.Kind == "num")
                {
                    var action = args[1];
                    var inner = Execute(action.Method, State.CloneNode(action.Target, new Dictionary<Node, Node>()),
                        new Node[0]);
                    if (inner == null) return Failure ?? "timed op body";
                    effects.Add(new JObject
                        { ["timed"] = args[0].Json["s"], ["duration"] = args[2].Json, ["effects"] = inner });
                    return null;
                }

                // game methods (Important!)
                if (receiver?.Kind == "ref" && !called.IsStatic && called.IsPublic && !called.IsGenericMethod &&
                    IsGameType(declaring))
                {
                    var signature = new JArray();
                    var jsonArgs = new JArray();
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        var type = parameters[i].ParameterType;
                        var arg = args[i];
                        var typeName = ArgumentTypeName(type, arg);
                        if (typeName == null) return "argument " + parameters[i].Name + " of " + declaring.Name + "." + name;
                        signature.Add(typeName);
                        jsonArgs.Add(ArgumentJson(arg));
                    }

                    if (!AllowedMethods.Contains(MethodKey(declaring.Name, name, signature.Select(t => (string)t))))
                        return "call not allow-listed " + declaring.Name + "." + name;

                    var effect = new JObject
                        { ["invoke"] = name, ["on"] = receiver.Path, ["sig"] = signature, ["args"] = jsonArgs };
                    effects.Add(effect);

                    var returnType = called.ReturnType;
                    if (returnType == typeof(void)) return null;
                    if (IsNumeric(returnType))
                    {
                        var tmp = NextTmp();
                        effect["store"] = tmp;
                        state.Push(Node.Num(new JObject { ["tmp"] = tmp }));
                    }
                    else
                    {
                        state.Push(new Node { Kind = "discard" });
                    }

                    return null;
                }

                return "call " + declaring?.Name + "." + name;
            }

            private static string ArgumentTypeName(Type type, Node arg)
            {
                if (arg == null) return null;
                if (type == typeof(float) || type == typeof(int) || type == typeof(bool) || type == typeof(double))
                    return arg.Kind == "num" ? type.Name : null;
                if (type.IsEnum && IsGameType(type)) return arg.Kind == "num" ? type.Name : null;
                if (type == typeof(string)) return arg.Kind == "str" || arg.Kind == "null" ? "String" : null;
                if (type == typeof(string[])) return arg.Kind == "strarr" || arg.Kind == "null" ? "String[]" : null;
                if (type == typeof(Vector2) || type == typeof(Vector3)) return arg.Kind == "pos" ? type.Name : null;
                if (AssetTypes.ContainsKey(type.Name) && AssetTypes[type.Name] == type)
                    return arg.Kind == "asset" || arg.Kind == "null" ? type.Name : null;
                if (IsGameComponent(type)) return arg.Kind == "ref" || arg.Kind == "null" ? type.Name : null;
                if (IsDataObjectType(type)) return arg.Kind == "dataobj" && arg.Type == type ? type.Name : null;
                return null;
            }

            private static JToken ArgumentJson(Node arg)
            {
                switch (arg.Kind)
                {
                    case "strarr":
                        return new JObject { ["strarr"] = new JArray(arg.Items.Select(i => i.Kind == "str" ? i.Json["s"] : JValue.CreateNull())) };
                    case "dataobj":
                    {
                        var fields = new JObject();
                        foreach (var pair in arg.Fields) fields[pair.Key.Name] = ArgumentJson(pair.Value);
                        return new JObject { ["new"] = arg.Type.Name, ["fields"] = fields };
                    }
                    case "pos":
                        return new JObject { ["pos"] = arg.Path };
                    default:
                        return arg.Json;
                }
            }
        }

        // ---

        private static class Replay
        {
            private static readonly Regex PathSegment = new Regex(@"(\.\w+|\[\d+\]|:\w+|\+\w+)", RegexOptions.Compiled);
            private static readonly Dictionary<string, MethodInfo> MethodCache = new Dictionary<string, MethodInfo>();

            internal sealed class Context
            {
                public readonly Body Body;
                public readonly Item Item;
                public readonly float Amount;
                public readonly Dictionary<string, float> Temps;
                public Limb Limb;

                public Context(Body body, Item item, float amount, Dictionary<string, float> temps = null)
                {
                    Body = body;
                    Item = item;
                    Amount = amount;
                    Temps = temps ?? new Dictionary<string, float>();
                }
            }

            internal static void Run(JArray effects, Context ctx)
            {
                if (effects == null || (ctx.Body == null && ctx.Limb == null)) return;

                foreach (var token in effects)
                {
                    if (!(token is JObject effect)) continue;
                    try
                    {
                        RunEffect(effect, ctx);
                    }
                    catch //(Exception e)
                    {
                       //CUCoreLibPlugin.Log?.LogDebug("CUCoreLib effect replay failed: " + e.Message);
                    }
                }
            }

            private static void RunEffect(JObject effect, Context ctx)
            {
                if (effect["if"] != null)
                {
                    Run((Eval(effect["if"], ctx) != 0f ? effect["then"] : effect["else"]) as JArray, ctx);
                    return;
                }

                if (effect["let"] != null)
                {
                    ctx.Temps[effect.Value<string>("let")] = Eval(effect["value"], ctx);
                    return;
                }

                if (effect["set"] != null)
                {
                    var target = ResolvePath(effect.Value<string>("on"), ctx);
                    var field = target?.GetType().GetField(effect.Value<string>("set"), BindingFlags.Public | BindingFlags.Instance);
                    if (field == null || field.IsInitOnly || !IsGameType(field.DeclaringType) || !IsNumeric(field.FieldType)) return;
                    var value = Eval(effect["value"], ctx);
                    if (float.IsNaN(value) || float.IsInfinity(value)) return;
                    field.SetValue(target, ConvertNumber(value, field.FieldType));
                    return;
                }

                if (effect["rand"] != null)
                {
                    var args = effect["args"] as JArray ?? new JArray();
                    float a = args.Count > 0 ? Eval(args[0], ctx) : 0f, b = args.Count > 1 ? Eval(args[1], ctx) : 0f;
                    float result;
                    switch (effect.Value<string>("rand"))
                    {
                        case "value":
                            result = Random.value;
                            break;
                        case "irange":
                            result = Random.Range((int)a, (int)b);
                            break;
                        default:
                            result = Random.Range(a, b);
                            break;
                    }

                    ctx.Temps[effect.Value<string>("store")] = result;
                    return;
                }

                if (effect["sound"] != null)
                {
                    var clip = effect.Value<string>("sound");
                    var at = ResolvePath(effect.Value<string>("at"), ctx) as Component;
                    if (string.IsNullOrWhiteSpace(clip) || at == null) return;
                    var args = effect["args"] as JArray ?? new JArray();
                    float Arg(int i, float fallback) => i < args.Count && args[i] is JObject o && o["null"] == null
                        ? Finite(Eval(o, ctx))
                        : fallback;
                    Sound.Play(clip, at.transform.position, Arg(0, 0f) != 0f, Arg(1, 1f) != 0f, null, Arg(3, 1f),
                        Arg(4, 1f), Arg(5, 0f) != 0f, Arg(6, 0f) != 0f);
                    return;
                }

                if (effect["sprite"] != null)
                {
                    var renderer = ResolvePath(effect.Value<string>("on"), ctx) as SpriteRenderer;
                    var sprite = LoadAsset(effect["sprite"]) as Sprite;
                    if (renderer != null && sprite != null) renderer.sprite = sprite;
                    return;
                }

                if (effect["destroy"] != null)
                {
                    if (ctx.Item != null) Object.Destroy(ctx.Item.gameObject);
                    return;
                }

                if (effect["timed"] != null)
                {
                    var inner = effect["effects"] as JArray;
                    var snapshot = new Context(ctx.Body, ctx.Item, ctx.Amount, new Dictionary<string, float>(ctx.Temps));
                    if (CoUtils.instance != null)
                        CoUtils.instance.DoTimedOp(effect.Value<string>("timed"), () => Run(inner, snapshot),
                            Finite(Eval(effect["duration"], ctx)));
                    return;
                }

                if (effect["invoke"] != null) Invoke(effect, ctx);
            }

            private static void Invoke(JObject effect, Context ctx)
            {
                var target = ResolvePath(effect.Value<string>("on"), ctx);
                if (target == null || (target is Object unityObject && unityObject == null)) return;

                var signature = (effect["sig"] as JArray)?.Select(t => (string)t).ToArray() ?? new string[0];
                var method = ResolveMethod(target.GetType(), effect.Value<string>("invoke"), signature);
                if (method == null) return;

                var parameters = method.GetParameters();
                var args = effect["args"] as JArray ?? new JArray();
                var values = new object[parameters.Length];
                for (var i = 0; i < parameters.Length; i++)
                    values[i] = BuildArgument(parameters[i].ParameterType, i < args.Count ? args[i] : null, ctx);

                var result = method.Invoke(target, values);
                var store = effect.Value<string>("store");
                if (store != null) ctx.Temps[store] = ToFloat(result);
            }

            private static MethodInfo ResolveMethod(Type type, string name, string[] signature)
            {
                var key = type.FullName + "|" + name + "|" + string.Join(",", signature);
                if (MethodCache.TryGetValue(key, out var cached)) return cached;

                MethodInfo found = null;
                var types = new Type[signature.Length];
                var ok = true;
                for (var i = 0; i < signature.Length && ok; i++)
                {
                    types[i] = ResolveArgumentType(signature[i]);
                    ok = types[i] != null;
                }

                if (ok)
                {
                    var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, types, null);
                    // Only game-assembly methods: never Unity/BCL methods such as SendMessage or Destroy.
                    if (method != null && IsGameType(method.DeclaringType) && !method.IsGenericMethod &&
                        AllowedMethods.Contains(MethodKey(method.DeclaringType.Name, method.Name, signature)))
                        found = method;
                }

                // Keys are host-chosen strings: bound the cache so a hostile snapshot cannot grow it forever.
                if (MethodCache.Count < 1024) MethodCache[key] = found;
                return found;
            }

            private static Type ResolveArgumentType(string name)
            {
                switch (name)
                {
                    case "Single": return typeof(float);
                    case "Int32": return typeof(int);
                    case "Boolean": return typeof(bool);
                    case "Double": return typeof(double);
                    case "String": return typeof(string);
                    case "String[]": return typeof(string[]);
                    case "Vector2": return typeof(Vector2);
                    case "Vector3": return typeof(Vector3);
                }

                if (AssetTypes.TryGetValue(name, out var asset)) return asset;
                var type = GameType(name);
                return type != null && (type.IsEnum || IsGameComponent(type) || IsDataObjectType(type)) ? type : null;
            }

            private static Type GameType(string name)
            {
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(new[] { '.', '+', '`', ',' }) >= 0) return null;
                return GameAssembly.GetType(name, false);
            }

            private static object BuildArgument(Type type, JToken json, Context ctx)
            {
                var node = json as JObject;
                if (node == null || node["null"] != null) return type.IsValueType ? Activator.CreateInstance(type) : null;

                if (IsNumeric(type)) return ConvertNumber(Finite(Eval(node, ctx)), type);
                if (type == typeof(string)) return node.Value<string>("s");
                if (type == typeof(string[])) return (node["strarr"] as JArray)?.Select(t => (string)t).ToArray();
                if (type == typeof(Vector2) || type == typeof(Vector3))
                {
                    var at = ResolvePath(node.Value<string>("pos"), ctx) as Component;
                    var position = at != null ? at.transform.position : Vector3.zero;
                    return type == typeof(Vector2) ? (object)(Vector2)position : position;
                }

                if (AssetTypes.ContainsValue(type)) return LoadAsset(node);
                if (IsGameComponent(type))
                {
                    var resolved = ResolvePath(node.Value<string>("ref"), ctx);
                    return type.IsInstanceOfType(resolved) ? resolved : null;
                }

                if (IsDataObjectType(type) && node.Value<string>("new") == type.Name)
                {
                    var instance = Activator.CreateInstance(type);
                    if (node["fields"] is JObject fields)
                        foreach (var property in fields.Properties())
                        {
                            var field = type.GetField(property.Name, BindingFlags.Public | BindingFlags.Instance);
                            if (field == null || field.IsInitOnly) continue;
                            var fieldType = field.FieldType;
                            if (!IsNumeric(fieldType) && fieldType != typeof(string) && fieldType != typeof(string[]) &&
                                !AssetTypes.ContainsValue(fieldType)) continue;
                            field.SetValue(instance, BuildArgument(fieldType, property.Value, ctx));
                        }

                    return instance;
                }

                return null;
            }

            private static object LoadAsset(JToken json)
            {
                if (!(json is JObject node)) return null;
                var path = node.Value<string>("asset");
                var typeName = node.Value<string>("type");
                if (string.IsNullOrEmpty(path) || typeName == null || !AssetTypes.TryGetValue(typeName, out var type)) return null;
                if (!IsAllowedAsset(path, type)) return null;
                return Resources.Load(path, type);
            }

            // Path grammar: body|item, then .field (game component or array field), [i], :Type (GetComponent),
            // +Type (GetComponent, else AddComponent). Types resolve from the game assembly only.
            private static object ResolvePath(string path, Context ctx)
            {
                if (string.IsNullOrEmpty(path)) return null;

                object current;
                string rest;
                if (path.StartsWith("body"))
                {
                    current = ctx.Body;
                    rest = path.Substring(4);
                }
                else if (path.StartsWith("item"))
                {
                    current = ctx.Item;
                    rest = path.Substring(4);
                }
                else if (path.StartsWith("limb"))
                {
                    current = ctx.Limb;
                    rest = path.Substring(4);
                }
                else return null;

                var matched = 0;
                foreach (Match match in PathSegment.Matches(rest))
                {
                    if (match.Index != matched) return null;
                    matched += match.Length;
                    if (current == null || (current is Object unityObject && unityObject == null)) return null;

                    var segment = match.Value;
                    var tail = segment.Substring(1);
                    switch (segment[0])
                    {
                        case '.':
                        {
                            var field = current.GetType().GetField(tail, BindingFlags.Public | BindingFlags.Instance);
                            if (field == null || !IsGameType(field.DeclaringType) ||
                                !AllowedFieldHops.Contains(field.DeclaringType.Name + "." + field.Name)) return null;
                            var type = field.FieldType;
                            if (!IsGameComponent(type) && !(type.IsArray && IsGameComponent(type.GetElementType()))) return null;
                            current = field.GetValue(current);
                            break;
                        }
                        case '[':
                        {
                            var array = current as Array;
                            var index = int.Parse(segment.Substring(1, segment.Length - 2));
                            if (array == null || index < 0 || index >= array.Length) return null;
                            current = array.GetValue(index);
                            break;
                        }
                        case ':':
                        case '+':
                        {
                            var component = current as Component;
                            var type = tail == "SpriteRenderer" && segment[0] == ':' ? typeof(SpriteRenderer) : GameType(tail);
                            if (component == null || type == null || !typeof(Component).IsAssignableFrom(type)) return null;
                            if (type != typeof(SpriteRenderer) && !IsGameComponent(type)) return null;
                            if (!(segment[0] == '+' ? AllowedAddComponents : AllowedGetComponents).Contains(type.Name)) return null;
                            var found = component.GetComponent(type);
                            if (found == null && segment[0] == '+' && typeof(MonoBehaviour).IsAssignableFrom(type) && !type.IsAbstract)
                                found = component.gameObject.AddComponent(type);
                            current = found;
                            break;
                        }
                    }
                }

                return matched == rest.Length ? current : null;
            }

            private static float Eval(JToken token, Context ctx)
            {
                if (!(token is JObject node)) return float.NaN;

                if (node["c"] != null) return node.Value<float>("c");
                if (node["arg"] != null) return ctx.Amount;
                if (node["tmp"] != null)
                    return ctx.Temps.TryGetValue(node.Value<string>("tmp"), out var temp) ? temp : float.NaN;

                if (node["get"] != null)
                {
                    var target = ResolvePath(node.Value<string>("on"), ctx);
                    var field = target?.GetType().GetField(node.Value<string>("get"), BindingFlags.Public | BindingFlags.Instance);
                    if (field == null || !IsGameType(field.DeclaringType) || !IsNumeric(field.FieldType)) return float.NaN;
                    return ToFloat(field.GetValue(target));
                }

                if (node["exists"] != null)
                {
                    var target = ResolvePath(node.Value<string>("exists"), ctx);
                    return target != null && !(target is Object unityObject && unityObject == null) ? 1f : 0f;
                }

                if (node["timedLeft"] != null)
                    return CoUtils.instance != null ? CoUtils.instance.DurationOf(node.Value<string>("timedLeft")) : 0f;

                if (node["not"] != null) return Eval(node["not"], ctx) != 0f ? 0f : 1f;

                if (node["cmp"] != null)
                {
                    var a = Eval(node["a"], ctx);
                    var b = Eval(node["b"], ctx);
                    switch (node.Value<string>("cmp"))
                    {
                        case "eq": return a == b ? 1f : 0f;
                        case "ne": return a != b ? 1f : 0f;
                        case "lt": return a < b ? 1f : 0f;
                        case "le": return a <= b ? 1f : 0f;
                        case "gt": return a > b ? 1f : 0f;
                        case "ge": return a >= b ? 1f : 0f;
                        default: return float.NaN;
                    }
                }

                if (node["fn"] != null)
                {
                    var args = (node["args"] as JArray ?? new JArray()).Select(a => Eval(a, ctx)).ToArray();
                    float A(int i) => i < args.Length ? args[i] : 0f;
                    switch (node.Value<string>("fn"))
                    {
                        case "Clamp01": return Mathf.Clamp01(A(0));
                        case "Clamp": return Mathf.Clamp(A(0), A(1), A(2));
                        case "Min": return Mathf.Min(A(0), A(1));
                        case "Max": return Mathf.Max(A(0), A(1));
                        case "Abs": return Mathf.Abs(A(0));
                        case "Round":
                        case "RoundToInt": return Mathf.Round(A(0));
                        case "Floor":
                        case "FloorToInt": return Mathf.Floor(A(0));
                        case "Ceil":
                        case "CeilToInt": return Mathf.Ceil(A(0));
                        case "Lerp": return Mathf.Lerp(A(0), A(1), A(2));
                        case "Sqrt": return Mathf.Sqrt(A(0));
                        case "Pow": return Mathf.Pow(A(0), A(1));
                        case "Sign": return Mathf.Sign(A(0));
                        case "MoveTowards": return Mathf.MoveTowards(A(0), A(1), A(2));
                        default: return float.NaN;
                    }
                }

                var left = Eval(node["a"], ctx);
                switch (node.Value<string>("op"))
                {
                    case "neg": return -left;
                    case "trunc": return (float)Math.Truncate(left);
                    case "add": return left + Eval(node["b"], ctx);
                    case "sub": return left - Eval(node["b"], ctx);
                    case "mul": return left * Eval(node["b"], ctx);
                    case "div": return left / Eval(node["b"], ctx);
                    case "rem": return left % Eval(node["b"], ctx);
                    default: return float.NaN;
                }
            }

            private static float ToFloat(object value)
            {
                switch (value)
                {
                    case float f: return f;
                    case double d: return (float)d;
                    case int i: return i;
                    case bool flag: return flag ? 1f : 0f;
                    case Enum e: return Convert.ToInt32(e);
                    default: return float.NaN;
                }
            }

            private static object ConvertNumber(float value, Type type)
            {
                if (type == typeof(float)) return value;
                if (type == typeof(double)) return (double)value;
                if (type == typeof(int)) return (int)value;
                if (type == typeof(bool)) return value != 0f;
                if (type.IsEnum) return Enum.ToObject(type, (int)value);
                return null;
            }

            private static float Finite(float value)
            {
                return float.IsNaN(value) || float.IsInfinity(value) ? 0f : value;
            }
        }
    }
}
