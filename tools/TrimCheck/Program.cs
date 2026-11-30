// TrimCheck: verifies that every type and member a plugin references exists in a (trimmed) set of assemblies,
// such as those extracted from ASF's single-file win-x64 release. Usage: TrimCheck <plugin.dll> <assemblies dir>
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

if (args.Length != 2) {
	Console.Error.WriteLine("Usage: TrimCheck <plugin.dll> <assemblies dir>");

	return 2;
}

Resolver resolver = new(args[1]);
using FileStream pluginStream = File.OpenRead(args[0]);
using PEReader pluginPe = new(pluginStream);
MetadataReader plugin = pluginPe.GetMetadataReader();
string pluginName = plugin.GetString(plugin.GetAssemblyDefinition().Name);

List<string> missing = [];
int checkedCount = 0;

foreach (TypeReferenceHandle handle in plugin.TypeReferences) {
	checkedCount++;
	TypeRefName name = TypeRefName.From(plugin, handle);

	if (name.Assembly == null) {
		continue; // nested in something unresolvable or module-local
	}

	if (resolver.FindType(name.Assembly, name.FullName) == null) {
		missing.Add($"type   {name.FullName}  (from {name.Assembly})");
	}
}

foreach (MemberReferenceHandle handle in plugin.MemberReferences) {
	MemberReference member = plugin.GetMemberReference(handle);
	string memberName = plugin.GetString(member.Name);

	TypeReferenceHandle? parentRef = member.Parent.Kind switch {
		HandleKind.TypeReference => (TypeReferenceHandle) member.Parent,
		HandleKind.TypeSpecification => GenericBase(plugin, (TypeSpecificationHandle) member.Parent),
		_ => null
	};

	if (parentRef == null) {
		continue; // refs to the plugin's own types or arrays
	}

	checkedCount++;
	TypeRefName parent = TypeRefName.From(plugin, parentRef.Value);

	if (parent.Assembly == null) {
		continue;
	}

	string wanted = member.GetKind() == MemberReferenceKind.Method ? MethodKey(plugin, member.Signature, memberName) : $"F:{memberName}";
	(MetadataReader Reader, TypeDefinitionHandle Type)? type = resolver.FindType(parent.Assembly, parent.FullName);

	if ((type == null) || !resolver.HasMember(type.Value.Reader, type.Value.Type, wanted)) {
		missing.Add($"member {parent.FullName}::{wanted}");
	}
}

Console.WriteLine($"{pluginName}: checked {checkedCount} references against {args[1]}");

if (missing.Count == 0) {
	Console.WriteLine("OK: every referenced type and member exists.");

	return 0;
}

Console.WriteLine($"MISSING ({missing.Count}):");

foreach (string line in missing.Distinct().Order()) {
	Console.WriteLine("  " + line);
}

return 1;

static TypeReferenceHandle? GenericBase(MetadataReader reader, TypeSpecificationHandle handle) {
	BlobReader blob = reader.GetBlobReader(reader.GetTypeSpecification(handle).Signature);

	if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance) {
		return null;
	}

	blob.ReadSignatureTypeCode(); // class / valuetype
	EntityHandle type = blob.ReadTypeHandle();

	return type.Kind == HandleKind.TypeReference ? (TypeReferenceHandle) type : null;
}

static string MethodKey(MetadataReader reader, BlobHandle signature, string name) {
	BlobReader blob = reader.GetBlobReader(signature);
	MethodSignature<string> sig = new SignatureDecoder<string, object?>(new NameProvider(), reader, null).DecodeMethodSignature(ref blob);

	return $"M:{name}`{sig.GenericParameterCount}({string.Join(",", sig.ParameterTypes)}):{sig.ReturnType}";
}

internal sealed record TypeRefName(string? Assembly, string FullName) {
	internal static TypeRefName From(MetadataReader reader, TypeReferenceHandle handle) {
		TypeReference type = reader.GetTypeReference(handle);
		string name = reader.GetString(type.Name);
		string ns = reader.GetString(type.Namespace);

		switch (type.ResolutionScope.Kind) {
			case HandleKind.AssemblyReference:
				return new TypeRefName(reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle) type.ResolutionScope).Name), ns.Length > 0 ? $"{ns}.{name}" : name);
			case HandleKind.TypeReference:
				TypeRefName outer = From(reader, (TypeReferenceHandle) type.ResolutionScope);

				return new TypeRefName(outer.Assembly, $"{outer.FullName}/{name}");
			default:
				return new TypeRefName(null, name);
		}
	}
}

internal sealed class NameProvider : ISignatureTypeProvider<string, object?> {
	public string GetArrayType(string elementType, ArrayShape shape) => $"{elementType}[{new string(',', shape.Rank - 1)}]";
	public string GetByReferenceType(string elementType) => elementType + "&";
	public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
	public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => $"{genericType}<{string.Join(",", typeArguments)}>";
	public string GetGenericMethodParameter(object? genericContext, int index) => $"!!{index}";
	public string GetGenericTypeParameter(object? genericContext, int index) => $"!{index}";
	public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => isRequired ? $"{unmodifiedType} modreq({modifier})" : unmodifiedType;
	public string GetPinnedType(string elementType) => elementType;
	public string GetPointerType(string elementType) => elementType + "*";
	public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
	public string GetSZArrayType(string elementType) => elementType + "[]";

	public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => Resolver.TypeDefName(reader, handle);
	public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => TypeRefName.From(reader, handle).FullName;
	public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
}

internal sealed class Resolver(string directory) {
	private readonly Dictionary<string, (PEReader Pe, MetadataReader Reader)?> Assemblies = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<(MetadataReader, TypeDefinitionHandle), HashSet<string>> MemberCache = [];

	internal (MetadataReader Reader, TypeDefinitionHandle Type)? FindType(string assembly, string fullName, int depth = 0) {
		if (depth > 8 || Load(assembly) is not { } loaded) {
			return null;
		}

		MetadataReader reader = loaded.Reader;

		foreach (TypeDefinitionHandle handle in reader.TypeDefinitions) {
			if (TypeDefName(reader, handle) == fullName) {
				return (reader, handle);
			}
		}

		// Follow type forwards (System.Runtime -> System.Private.CoreLib etc.)
		string topLevel = fullName.Split('/')[0];

		foreach (ExportedTypeHandle handle in reader.ExportedTypes) {
			ExportedType exported = reader.GetExportedType(handle);
			string ns = reader.GetString(exported.Namespace);
			string name = reader.GetString(exported.Name);

			if ((ns.Length > 0 ? $"{ns}.{name}" : name) == topLevel && exported.Implementation.Kind == HandleKind.AssemblyReference) {
				string target = reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle) exported.Implementation).Name);

				return FindType(target, fullName, depth + 1);
			}
		}

		return null;
	}

	internal bool HasMember(MetadataReader reader, TypeDefinitionHandle type, string key, int depth = 0) {
		if (depth > 16) {
			return false;
		}

		if (!MemberCache.TryGetValue((reader, type), out HashSet<string>? members)) {
			members = [];
			TypeDefinition definition = reader.GetTypeDefinition(type);
			NameProvider provider = new();

			foreach (MethodDefinitionHandle handle in definition.GetMethods()) {
				MethodDefinition method = reader.GetMethodDefinition(handle);
				MethodSignature<string> sig = method.DecodeSignature(provider, null);
				members.Add($"M:{reader.GetString(method.Name)}`{sig.GenericParameterCount}({string.Join(",", sig.ParameterTypes)}):{sig.ReturnType}");
			}

			foreach (FieldDefinitionHandle handle in definition.GetFields()) {
				members.Add($"F:{reader.GetString(reader.GetFieldDefinition(handle).Name)}");
			}

			MemberCache[(reader, type)] = members;
		}

		if (members.Contains(key)) {
			return true;
		}

		// Members can be inherited from a base type
		EntityHandle baseType = reader.GetTypeDefinition(type).BaseType;

		if (baseType.IsNil) {
			return false;
		}

		(MetadataReader Reader, TypeDefinitionHandle Type)? resolved = baseType.Kind switch {
			HandleKind.TypeDefinition => (reader, (TypeDefinitionHandle) baseType),
			HandleKind.TypeReference when TypeRefName.From(reader, (TypeReferenceHandle) baseType) is { Assembly: { } asm } name => FindType(asm, name.FullName),
			_ => null
		};

		return resolved != null && HasMember(resolved.Value.Reader, resolved.Value.Type, key, depth + 1);
	}

	internal static string TypeDefName(MetadataReader reader, TypeDefinitionHandle handle) {
		TypeDefinition type = reader.GetTypeDefinition(handle);
		string name = reader.GetString(type.Name);

		if (type.IsNested) {
			return $"{TypeDefName(reader, type.GetDeclaringType())}/{name}";
		}

		string ns = reader.GetString(type.Namespace);

		return ns.Length > 0 ? $"{ns}.{name}" : name;
	}

	private (PEReader Pe, MetadataReader Reader)? Load(string assembly) {
		if (Assemblies.TryGetValue(assembly, out (PEReader Pe, MetadataReader Reader)? cached)) {
			return cached;
		}

		string path = Path.Combine(directory, assembly + ".dll");
		(PEReader Pe, MetadataReader Reader)? result = null;

		if (File.Exists(path)) {
			PEReader pe = new(File.OpenRead(path));

			if (pe.HasMetadata) {
				result = (pe, pe.GetMetadataReader());
			}
		}

		Assemblies[assembly] = result;

		return result;
	}
}
