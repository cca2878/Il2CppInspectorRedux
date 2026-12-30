using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Il2CppInspector.Cpp.UnityHeaders;
using Il2CppInspector.Model;
using Il2CppInspector.Next.BinaryMetadata;
using Il2CppInspector.Next.Metadata;
using Il2CppInspector.Outputs;
using Il2CppInspector.Reflection;
using NUnit.Framework;
using Attr = System.Reflection.TypeAttributes;

namespace Il2CppInspector;

public partial class TestFieldOffsets
{
    // Artificial names. Only the paired IL type records and their use as
    // actual arguments of registered MethodSpecs identify the shared bodies.
    private static TypeModel SharedFixture(bool validPair = true, bool byRef = false, bool nullSlot = false) {
        var package = Load(null, [], (md, bin) => {
            string[] names = ["System", "Object", "ValueType", "Bits", "Other", "Owner",
                "T", "Transfer", "result", "Int32", "Void"];
            for (int i = 0; i < names.Length; i++)
                md.Strings[i + 4] = names[i];
            md.Images = [Record<Il2CppImageDefinition>(("NameIndex", 1), ("TypeCount", 7u))];
            md.Types = [Type(5, -1), Type(6, 0), Type(7, 1, true, true),
                Type(8, 1, false, validPair), Type(9, 0), Type(13, 1, true), Type(14, 1, true)];
            md.Fields = [];
            md.Methods = [Record<Il2CppMethodDefinition>(("NameIndex", 11), ("DeclaringType", 4),
                ("GenericContainerIndex", 0), ("Token", 0x06000001u), ("Flags", (ushort)16),
                ("ReturnType", 7), ("ParameterCount", (ushort)2), ("ReturnParameterToken", 0x08000003u))];
            md.Params = [Record<Il2CppParameterDefinition>(("NameIndex", 12), ("TypeIndex", 7), ("Token", 0x08000001u)),
                Record<Il2CppParameterDefinition>(("NameIndex", 3), ("TypeIndex", 5), ("Token", 0x08000002u))];
            md.GenericContainers = [Record<Il2CppGenericContainer>(("IsMethod", 1), ("TypeArgc", 1))];
            md.GenericParameters = [Record<Il2CppGenericParameter>(("NameIndex", 10))];
            bin.ModuleMethodPointers[default] = [0];
            bin.MethodInvokerIndices[default] = [-1];
            bin.Set("MethodInvokePointers", new ulong[] { 160, 176, 192, 208 });
            bin.Set("TypeDefinitionSizes", new[] { 16, 16, 24, 8, 16, 20, 16 }.Select(n =>
                new Il2CppTypeDefinitionSizes { InstanceSize = (uint)n, NativeSize = -1 }).ToImmutableArray());
            var refs = Enumerable.Range(0, 7).Select(i => new Il2CppType {
                Type = i is 2 or 3 or 5 or 6 ? Il2CppTypeEnum.IL2CPP_TYPE_VALUETYPE : Il2CppTypeEnum.IL2CPP_TYPE_CLASS,
                Data = new() { Value = (ulong)i }, ValueType = i is 2 or 5 or 6
            }).Append(new Il2CppType { Type = Il2CppTypeEnum.IL2CPP_TYPE_MVAR, ByRef = byRef });
            bin.Set("TypeReferences", refs.ToImmutableArray());
            var stream = (Image)bin.Image;
            var map = new Dictionary<ulong, int>();
            var inst = ImmutableArray.CreateBuilder<Il2CppGenericInst>();
            var specs = ImmutableArray.CreateBuilder<Il2CppMethodSpec>();
            foreach (var i in new[] { 2, 3, 5 }) {
                ulong key = 256 + (ulong)i;
                map[key] = i;
                var spec = new Il2CppMethodSpec { ClassIndexIndex = -1, MethodIndexIndex = inst.Count };
                bin.GenericMethodPointers[spec] = nullSlot && i == 5 ? 0 : (ulong)(32 + inst.Count * 16);
                bin.GenericMethodInvokerIndices[spec] = nullSlot && i == 5 ? -1 : inst.Count;
                specs.Add(spec);
                inst.Add(new Il2CppGenericInst { TypeArgc = 1, TypeArgv = (ulong)stream.Position });
                stream.Write(BitConverter.GetBytes(key));
            }
            bin.Set("AllGenericMethodPointers", bin.GenericMethodPointers.Values.ToArray());
            bin.Set("MethodSpecs", specs.ToImmutable());
            bin.Set("GenericInstances", inst.ToImmutable());
            bin.Set("TypeReferenceIndicesByAddress", map);
        });
        return new TypeModel(package);

        static Il2CppTypeDefinition Type(int name, int parent, bool value = false, bool abstractType = false) =>
            Record<Il2CppTypeDefinition>(("NameIndex", name), ("NamespaceIndex", 4), ("ByValTypeIndex", name >= 13 ? name-8 : name-5),
                ("GenericContainerIndex", -1), ("DeclaringTypeIndex", -1), ("ParentIndex", parent),
                ("Flags", abstractType ? Attr.Abstract : Attr.AutoLayout), ("MethodCount", (ushort)(name == 9 ? 1 : 0)),
                ("Bitfield", MemoryMarshal.Read<Il2CppTypeDefinitionBitfield>(BitConverter.GetBytes(value ? 1u : 0u))));
    }

    [Test]
    public void InvokerVersionBoundaryAndRegisteredSlots() {
        var model = SharedFixture();
        var invoker = model.MethodInvokers[0];
        Assert.That(invoker.GetSignature("5.6.0"), Does.StartWith("void* ").And.Not.Contains("Il2CppMethodPointer"));
        Assert.That(invoker.GetSignature("2020.3.0"), Does.StartWith("void* ").And.EndsWith("void** args)"));
        Assert.That(invoker.GetSignature("2021.1.0"), Does.StartWith("void ").And.EndsWith("void** args, void* returnValue)"));
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        string path = Path.GetTempFileName();
        try {
            new JSONMetadata(app).Write(path);
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var entries = json.RootElement.GetProperty("addressMap").GetProperty("methodInvokers").EnumerateArray().ToArray();
            Assert.That(entries.Length, Is.EqualTo(4));
            Assert.That(entries.Select(e => e.GetProperty("name").GetString()), Is.Unique);
            foreach (var entry in entries)
                Assert.That(entry.GetProperty("signature").GetString(), Does.StartWith("void " + entry.GetProperty("name").GetString() + "("));
        } finally { File.Delete(path); }
    }

    [Test]
    public void ConstructedMethodsKeepLogicalParametersAndTokens() {
        foreach (var method in SharedFixture().GenericMethods.Values.Cast<MethodInfo>()) {
            Assert.That(method.MetadataToken, Is.EqualTo(0x06000001));
            Assert.That(method.ReturnParameter.MetadataToken, Is.EqualTo(0x08000003));
            Assert.That(method.DeclaredParameters[0].MetadataToken, Is.EqualTo(0x08000001));
            Assert.That(method.DeclaredParameters[1].DeclaringMethod, Is.SameAs(method));
            Assert.That(method.DeclaredParameters[1].Index, Is.EqualTo(1));
        }
    }

    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    public void SharedStorageAndNativeSlotsAreIndependent(bool pair, bool byRef) {
        var model = SharedFixture(pair, byRef);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        var marker = app.Types[model.TypesByDefinitionIndex[2]].CppValueType;
        Assert.That(marker.SizeBytes, Is.EqualTo(pair ? 8 : 1));
        foreach (var method in model.GenericMethods.Values.Cast<MethodInfo>()) {
            var signature = app.Methods[method].CppFnPtrType;
            var arg = method.GetGenericArguments().Single();
            bool variable = pair && !byRef && arg.Index != 5;
            Assert.That(signature.Arguments.Count, Is.EqualTo(variable ? 4 : 3));
            Assert.That(signature.Arguments.Last().Name, Is.EqualTo("method"));
            Assert.That(method.DeclaredParameters.Count, Is.EqualTo(2));
            Assert.That(method.ReturnType, Is.SameAs(byRef ? arg.MakeByRefType() : arg));
            if (variable) {
                Assert.That(signature.ReturnType.Name, Is.EqualTo("void"));
                Assert.That(signature.Arguments[0].Type.Name, Is.EqualTo("void *"));
                Assert.That(signature.Arguments[2].Type.Name, Is.EqualTo("void *"));
                Assert.That(signature.Arguments.Select(p => p.Name), Is.Unique);
            } else Assert.That(signature.ReturnType.Name, Is.Not.EqualTo("void"));
        }
    }

    [Test]
    public void RegisteredNullSlotHasIdentityButNoBody() {
        var model = SharedFixture(nullSlot: true);
        var (spec, method) = model.GenericMethods.Last();
        Assert.That(model.Package.GetGenericMethodPointer(spec), Is.Null);
        Assert.That(method.VirtualAddress, Is.Null);
        Assert.That(method.GetMethodBody(), Is.Null);
        var app = new AppModel(model, false).Build(new UnityVersion("6000.0.58f2"));
        Assert.That(app.Methods[method].HasCompiledCode, Is.False);
    }

    [Test]
    public void MissingModuleInvokerTableDoesNotBindFirstSlot() {
        var model = SharedFixture();
        model.Package.Binary.MethodInvokerIndices[default] = [];
        var definition = model.MethodsByDefinitionIndex.Single();
        Assert.That(model.Package.GetInvokerIndex(default, default, definition.Definition, 0,
            definition.DeclaringType.Definition, definition.DeclaringType.Index), Is.EqualTo(-1));
    }
}
