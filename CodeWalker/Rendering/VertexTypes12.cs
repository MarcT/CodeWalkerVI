using CodeWalker.GameFiles;
using System.Collections.Generic;
using System.Linq;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of VertexTypeGTAV.GetLayout. The ~30 VertexType* structs
    /// in VertexTypes.cs are plain data (no D3D11 types) and are reused as-is --
    /// only the InputElement[] builder needed porting, since SharpDX.Direct3D11.InputElement
    /// and SharpDX.DXGI.Format differ from their Vortice equivalents.
    /// </summary>
    public static class VertexTypeGTAV12
    {
        public static Format GetDXGIFormat(VertexComponentType type)
        {
            switch (type)
            {
                case VertexComponentType.Nothing: return Format.Unknown;
                case VertexComponentType.Half2: return Format.R16G16_Float;
                case VertexComponentType.Float: return Format.R32_Float;
                case VertexComponentType.Half4: return Format.R16G16B16A16_Float;
                case VertexComponentType.FloatUnk: return Format.Unknown;
                case VertexComponentType.Float2: return Format.R32G32_Float;
                case VertexComponentType.Float3: return Format.R32G32B32_Float;
                case VertexComponentType.Float4: return Format.R32G32B32A32_Float;
                case VertexComponentType.UByte4: return Format.R8G8B8A8_UInt;
                case VertexComponentType.Colour: return Format.R8G8B8A8_UNorm;
                case VertexComponentType.RGBA8SNorm: return Format.R8G8B8A8_SNorm;
                default: return Format.Unknown;
            }
        }

        public static InputElementDescription[] GetLayout(VertexType componentsFlags, VertexDeclarationTypes componentsTypes = VertexDeclarationTypes.GTAV1)
        {
            List<InputElementDescription> inputElements = new List<InputElementDescription>();

            var types = (ulong)componentsTypes;
            var flags = (uint)componentsFlags;

            uint offset = 0;

            for (int k = 0; k < 16; k++)
            {
                if (((flags >> k) & 0x1) == 1)
                {
                    var componentType = (VertexComponentType)((types >> k * 4) & 0x0000000F);

                    if (componentType == VertexComponentType.Nothing) continue; // should never hit this

                    var componentTypeSize = VertexComponentTypes.GetSizeInBytes(componentType);
                    var format = GetDXGIFormat(componentType);

                    if (componentTypeSize == 0 || format == Format.Unknown) continue;

                    uint index = (uint)inputElements.Where(e => e.SemanticName.Equals(VertexTypeGTAV.Semantics[k])).Count();
                    inputElements.Add(new InputElementDescription(VertexTypeGTAV.Semantics[k], index, format, offset, 0));

                    offset += (uint)componentTypeSize;
                }
            }

            return inputElements.ToArray();
        }
    }
}
