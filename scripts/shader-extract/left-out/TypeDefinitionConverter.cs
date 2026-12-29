using System;
using System.Collections.Generic;
using Mono.Cecil;

namespace AnimeStudio
{
    /// <summary>Written for Gamey: stands in for AnimeStudio's script export, which needs code from Unity. Gamey only reads shaders.</summary>
    public class TypeDefinitionConverter
    {
        public TypeDefinitionConverter(TypeDefinition typeDef, SerializedTypeHelper helper, int indent) { }
        public List<TypeTreeNode> ConvertToTypeTreeNodes() => throw new NotSupportedException("This build of AnimeStudio only exports shaders.");
    }
}
