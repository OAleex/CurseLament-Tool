using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace CurseLament_Tool
{
    public static class TextureExtractor
    {
        private const uint ResourceMagic = 0x29857294;
        private const int ResourceHeaderSize = 0x80;
        private const int ContainerIndexOffset = 0x10;
        private static readonly byte[] ResourceMagicTag = { 0x94, 0x72, 0x85, 0x29, 0x01, 0x00, 0x00, 0x00 };

        public static TextureExtractResult ExtractFromIdx(string idxPath)
        {
            var folderPath = Path.Combine(
                Path.GetDirectoryName(idxPath) ?? string.Empty,
                Path.GetFileNameWithoutExtension(idxPath));

            if (!Directory.Exists(folderPath))
            {
                throw new DirectoryNotFoundException();
            }

            return ExtractFromFolder(folderPath);
        }

        public static TextureExtractResult ExtractFromFolder(string inputFolder)
        {
            return ExtractFromFiles(GetNumberedBinPaths(inputFolder).ToArray());
        }

        public static TextureExtractResult ExtractFromFiles(string[] inputFiles)
        {
            if (inputFiles == null || inputFiles.Length == 0)
            {
                throw new InvalidDataException();
            }

            var baseFolder = Path.GetDirectoryName(inputFiles[0]) ?? string.Empty;
            foreach (var filePath in inputFiles)
            {
                if (!File.Exists(filePath))
                {
                    throw new FileNotFoundException();
                }

                if (!string.Equals(Path.GetDirectoryName(filePath) ?? string.Empty, baseFolder, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException();
                }
            }

            var selectedFiles = new List<string>(inputFiles);
            selectedFiles.Sort(delegate (string a, string b)
            {
                return GetBinNumber(a).CompareTo(GetBinNumber(b));
            });

            var totalTextures = 0;
            string lastOutputFolder = string.Empty;
            string lastOutputIdxPath = string.Empty;
            var processedFiles = 0;
            var skippedFiles = 0;
            var sync = new object();

            Parallel.ForEach(
                selectedFiles,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount) },
                fullPath =>
            {
                try
                {
                    var fileName = Path.GetFileName(fullPath);
                    var data = File.ReadAllBytes(fullPath);
                    if (!LooksLikeContainer(data))
                    {
                        lock (sync)
                        {
                            skippedFiles++;
                        }

                        return;
                    }

                    var outputFolder = Path.Combine(baseFolder, Path.GetFileNameWithoutExtension(fullPath));
                    var outputFolderName = Path.GetFileName(outputFolder);
                    var outputIdxPath = outputFolder + ".idx";
                    var grayFolder = Path.Combine(outputFolder, "gray");
                    var groupsFolder = Path.Combine(outputFolder, "groups");
                    var textureLines = new List<string>();

                    ResetFolder(outputFolder);
                    Directory.CreateDirectory(grayFolder);
                    Directory.CreateDirectory(groupsFolder);

                    ExtractContainerToOutput(
                        fileName,
                        data,
                        grayFolder,
                        groupsFolder,
                        outputFolderName,
                        textureLines);

                    var lines = new List<string>();
                    lines.Add(textureLines.Count.ToString());
                    lines.AddRange(textureLines);
                    File.WriteAllLines(outputIdxPath, lines);

                    lock (sync)
                    {
                        totalTextures += textureLines.Count;
                        lastOutputFolder = outputFolder;
                        lastOutputIdxPath = outputIdxPath;
                        processedFiles++;
                    }
                }
                catch
                {
                    lock (sync)
                    {
                        skippedFiles++;
                    }
                }
            });

            return new TextureExtractResult
            {
                OutputFolder = lastOutputFolder,
                OutputIdxPath = lastOutputIdxPath,
                TextureCount = totalTextures,
                ProcessedFiles = processedFiles,
                SkippedFiles = skippedFiles,
            };
        }

        private static List<string> GetNumberedBinPaths(string inputFolder)
        {
            var paths = new List<string>(Directory.GetFiles(inputFolder, "*.bin"));
            paths.Sort(delegate (string a, string b)
            {
                return GetBinNumber(a).CompareTo(GetBinNumber(b));
            });
            return paths;
        }

        private static int GetBinNumber(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            int value;
            if (int.TryParse(name, out value))
            {
                return value;
            }

            return int.MaxValue;
        }

        private static string BuildImageStem(string containerStem, string resourceName)
        {
            var name = Path.GetFileNameWithoutExtension(resourceName);
            var parts = name.Split('_');

            if (parts.Length >= 2 && parts[parts.Length - 1].StartsWith("id", StringComparison.OrdinalIgnoreCase))
            {
                var id = parts[parts.Length - 1].Substring(2).ToUpperInvariant();
                if (parts.Length >= 3)
                {
                    return containerStem + "_" + id + "_" + parts[1];
                }

                return containerStem + "_" + id;
            }

            return containerStem + "_" + name;
        }

        private static string BuildPaletteStem(string resourceName)
        {
            var name = Path.GetFileNameWithoutExtension(resourceName);
            var parts = name.Split('_');

            if (parts.Length >= 2 && parts[parts.Length - 1].StartsWith("id", StringComparison.OrdinalIgnoreCase))
            {
                var id = parts[parts.Length - 1].Substring(2).ToUpperInvariant();
                if (parts.Length >= 3)
                {
                    return id + "_" + parts[1];
                }

                return id;
            }

            return name;
        }

        private static List<string> ReadIdxEntries(string idxPath)
        {
            var lines = new List<string>();
            foreach (var rawLine in File.ReadAllLines(idxPath))
            {
                var line = rawLine.Trim();
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }

            if (lines.Count < 2)
            {
                throw new InvalidDataException();
            }

            int total;
            if (!int.TryParse(lines[0], out total))
            {
                throw new InvalidDataException();
            }

            lines.RemoveAt(0);

            if (lines.Count != total)
            {
                throw new InvalidDataException();
            }

            return lines;
        }

        private static bool IsNumberedBin(string fileName)
        {
            if (!fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var name = Path.GetFileNameWithoutExtension(fileName);
            if (name.Length == 0)
            {
                return false;
            }

            foreach (var ch in name)
            {
                if (!char.IsDigit(ch))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool LooksLikeContainer(byte[] data)
        {
            if (data.Length < ContainerIndexOffset)
            {
                return false;
            }

            var entryCount = (int)ReadUInt32(data, 0);
            if (entryCount <= 0)
            {
                return false;
            }

            var tableEnd = ContainerIndexOffset + entryCount * 16;
            if (tableEnd > data.Length)
            {
                return false;
            }

            var validEntries = 0;
            var limit = Math.Min(entryCount, 32);

            for (var i = 0; i < limit; i++)
            {
                var offset = ContainerIndexOffset + i * 16;
                var entryOffset = (int)ReadUInt32(data, offset + 8);
                var entrySize = (int)ReadUInt32(data, offset + 12);
                if (entryOffset > 0 && entrySize > 0 && entryOffset + entrySize <= data.Length)
                {
                    validEntries++;
                }
            }

            return validEntries > 0;
        }

        private static List<ContainerResource> LoadContainerResources(byte[] data)
        {
            var entryCount = (int)ReadUInt32(data, 0);
            var candidates = new SortedDictionary<int, ContainerCandidate>();

            for (var outerIndex = 0; outerIndex < entryCount; outerIndex++)
            {
                var offset = ContainerIndexOffset + outerIndex * 16;
                var outerId = (int)ReadUInt32(data, offset + 0);
                var outerOffset = (int)ReadUInt32(data, offset + 8);
                var outerSize = (int)ReadUInt32(data, offset + 12);

                if (outerOffset <= 0 || outerSize <= 0 || outerOffset + outerSize > data.Length)
                {
                    continue;
                }

                var raw = Slice(data, outerOffset, outerSize);
                var magicPositions = FindAllMagic(raw);

                for (var i = 0; i < magicPositions.Count; i++)
                {
                    var magicPos = magicPositions[i];
                    var absoluteMagic = outerOffset + magicPos;
                    var name = magicPositions.Count == 1
                        ? string.Format("{0:000}_id{1:X4}.bin", outerIndex, outerId)
                        : string.Format("{0:000}_{1}_id{2:X4}.bin", outerIndex, i, outerId);

                    if (!candidates.ContainsKey(absoluteMagic))
                    {
                        candidates.Add(absoluteMagic, new ContainerCandidate
                        {
                            Name = name,
                            MagicAbsoluteOffset = absoluteMagic,
                            OuterIndex = outerIndex,
                        });
                    }
                }
            }

            var resources = new List<ContainerResource>();
            var candidateList = new List<ContainerCandidate>(candidates.Values);

            for (var i = 0; i < candidateList.Count; i++)
            {
                var candidate = candidateList[i];
                var nextMagic = (i + 1 < candidateList.Count) ? candidateList[i + 1].MagicAbsoluteOffset : data.Length;
                var decodeEnd = nextMagic;

                if (candidate.MagicAbsoluteOffset + 12 <= data.Length)
                {
                    var declaredTotal = (int)ReadUInt32(data, candidate.MagicAbsoluteOffset + 8);
                    if (declaredTotal >= ResourceHeaderSize && candidate.MagicAbsoluteOffset + declaredTotal <= data.Length)
                    {
                        decodeEnd = candidate.MagicAbsoluteOffset + declaredTotal;
                    }
                }

                var decodeRaw = Slice(data, candidate.MagicAbsoluteOffset, decodeEnd - candidate.MagicAbsoluteOffset);
                var meta = ParseResourceBlob(resources.Count, candidate.Name, decodeRaw);

                resources.Add(new ContainerResource
                {
                    Name = candidate.Name,
                    DecodeRaw = decodeRaw,
                    Meta = meta,
                    OuterIndex = candidate.OuterIndex,
                    SortOffset = candidate.MagicAbsoluteOffset,
                });
            }

            return resources;
        }

        private static void ExtractContainerToOutput(
            string fileName,
            byte[] data,
            string grayFolder,
            string groupsFolder,
            string outputFolderName,
            List<string> textureLines)
        {
            var containerStem = Path.GetFileNameWithoutExtension(fileName);
            var resources = LoadContainerResources(data);
            var palette4Candidates = new Dictionary<string, ActivePalette4>();
            var palette8Candidates = new Dictionary<string, ActivePalette8>();

            foreach (var resource in resources)
            {
                var meta = resource.Meta;
                var raw = GetPayload(resource);

                if (meta.Kind == "palette_256" || meta.Kind == "palette_256_extra_tail")
                {
                    var palette4 = BuildPalette4From256(resource, raw, meta.Width, meta.Height, "shared palette entry");
                    var palette8 = BuildPalette8From256(resource, raw, meta.Width, meta.Height, "shared palette entry");

                    if (palette4 != null)
                    {
                        palette4Candidates[meta.Name] = palette4;
                    }

                    if (palette8 != null)
                    {
                        palette8Candidates[meta.Name] = palette8;
                    }

                    continue;
                }

                var headerPalette = TryHeaderPalette16(resource);
                if (headerPalette != null)
                {
                    var palette4 = BuildPalette4From16(resource, headerPalette, meta.Width, meta.Height, "descriptor header 16-color palette");
                    if (palette4 != null)
                    {
                        palette4Candidates[meta.Name] = palette4;
                    }

                    continue;
                }

                var descriptorPalette = TryDescriptorPaletteBlob(resource, raw);
                if (descriptorPalette != null)
                {
                    var palette4 = BuildPalette4From256(resource, Slice(raw, 0, 1024), meta.Width, meta.Height, "descriptor raw palette blob");
                    var palette8 = BuildPalette8FromColors(resource, descriptorPalette, meta.Width, meta.Height, "descriptor raw palette blob");

                    if (palette4 != null)
                    {
                        palette4Candidates[meta.Name] = palette4;
                    }

                    if (palette8 != null)
                    {
                        palette8Candidates[meta.Name] = palette8;
                    }
                }
            }

            ActivePalette4 activePalette4 = null;
            ActivePalette8 activePalette8 = null;
            var recentPalette4Names = new List<string>();

            foreach (var resource in resources)
            {
                if (palette4Candidates.ContainsKey(resource.Meta.Name))
                {
                    activePalette4 = palette4Candidates[resource.Meta.Name];
                    recentPalette4Names.Remove(resource.Meta.Name);
                    recentPalette4Names.Add(resource.Meta.Name);
                    while (recentPalette4Names.Count > 4)
                    {
                        recentPalette4Names.RemoveAt(0);
                    }
                }

                if (palette8Candidates.ContainsKey(resource.Meta.Name))
                {
                    activePalette8 = palette8Candidates[resource.Meta.Name];
                }

                var image = TryExtractGrayImage(resource);
                if (image == null)
                {
                    continue;
                }

                var imageStem = BuildImageStem(containerStem, resource.Meta.Name);
                var grayPath = Path.Combine(grayFolder, imageStem + ".png");
                SaveGrayPng(image, grayPath);

                textureLines.Add(
                    Path.Combine(outputFolderName, "gray", imageStem + ".png") + "|" +
                    fileName + "|" +
                    resource.Meta.Name + "|" +
                    image.Kind + "|" +
                    image.Width + "|" +
                    image.Height);

                var groupFolder = Path.Combine(groupsFolder, imageStem);
                Directory.CreateDirectory(groupFolder);

                if (image.BitsPerPixel == 4)
                {
                    var variantSources = GetVariantPalette4Sources(resource, recentPalette4Names, palette4Candidates, activePalette4);
                    foreach (var source in variantSources)
                    {
                        Export4BppPaletteVariants(source, image, groupFolder, imageStem);
                    }
                }

                var selectedColors = image.Colors;

                if (selectedColors == null && image.BitsPerPixel == 4)
                {
                    var headerPalette = TryImageHeaderPalette16(resource);
                    if (headerPalette != null)
                    {
                        selectedColors = headerPalette;
                    }
                    else
                    {
                        var sources = GetSelectedPalette4Sources(resource, recentPalette4Names, palette4Candidates, activePalette4);
                        var best = ChooseBest4BppSource(sources, image);
                        if (best != null)
                        {
                            selectedColors = best.Choice.Colors;
                        }
                    }
                }

                if (selectedColors == null && image.BitsPerPixel == 8 && activePalette8 != null)
                {
                    selectedColors = activePalette8.Colors;
                }

                if (selectedColors != null)
                {
                    SaveColorPng(image, selectedColors, Path.Combine(groupFolder, imageStem + ".png"));
                }
            }
        }

        private static ResourceMeta ParseResourceBlob(int index, string name, byte[] data)
        {
            var headerOffset = FindFirstMagic(data, 0);
            if (headerOffset < 0)
            {
                throw new InvalidDataException();
            }

            var magic = ReadUInt32(data, headerOffset + 0x00);
            if (magic != ResourceMagic)
            {
                throw new InvalidDataException();
            }

            var totalSize = (int)ReadUInt32(data, headerOffset + 0x08);
            var resourceId = (int)ReadUInt32(data, headerOffset + 0x0C);
            var width = ReadUInt16(data, headerOffset + 0x14);
            var height = ReadUInt16(data, headerOffset + 0x16);
            var field1C = ReadUInt32(data, headerOffset + 0x1C);
            var field24 = ReadUInt32(data, headerOffset + 0x24);
            var payloadSize = Math.Max(0, data.Length - headerOffset - ResourceHeaderSize);
            var kind = InferKind(payloadSize, width, height, field1C, field24);

            return new ResourceMeta
            {
                Index = index,
                Name = name,
                HeaderOffset = headerOffset,
                ResourceId = resourceId,
                TotalSize = totalSize,
                Width = width,
                Height = height,
                Field1C = field1C,
                Field24 = field24,
                Kind = kind,
            };
        }

        private static string InferKind(int payloadSize, int width, int height, uint field1C, uint field24)
        {
            var pixels = width * height;

            if (payloadSize == 0)
            {
                return "empty_descriptor";
            }

            if (field1C == 0x10100001 && field24 == 0x40 && payloadSize == 1024)
            {
                return "palette_256";
            }

            if (field1C == 0x10100001 && field24 == 0x40 && payloadSize > 1024 && payloadSize <= 2048)
            {
                return "palette_256_extra_tail";
            }

            if (pixels > 0 && payloadSize == pixels / 2)
            {
                return "image_4bpp";
            }

            if (pixels > 0 && payloadSize == pixels)
            {
                return "image_8bpp";
            }

            if (pixels > 0 && payloadSize == (pixels / 2) + 1024)
            {
                return "image_4bpp_embedded_palette";
            }

            if (pixels > 0 && payloadSize == pixels + 1024)
            {
                return "image_8bpp_embedded_palette";
            }

            if (pixels > 0 && payloadSize > (pixels / 2) && payloadSize < pixels)
            {
                return "image_4bpp_extra_tail";
            }

            if (pixels > 0 && payloadSize > pixels)
            {
                return "image_8bpp_extra_tail";
            }

            return "unknown";
        }

        private static byte[] GetPayload(ContainerResource resource)
        {
            var rawOffset = resource.Meta.HeaderOffset + ResourceHeaderSize;
            if (rawOffset > resource.DecodeRaw.Length)
            {
                return new byte[0];
            }

            return Slice(resource.DecodeRaw, rawOffset, resource.DecodeRaw.Length - rawOffset);
        }

        private static ActivePalette4 BuildPalette4From256(ContainerResource resource, byte[] rawPalette, int width, int height, string sourceKind)
        {
            var variants = new List<PaletteVariant4>();
            var unswizzledColors = DecodePalette256(Slice(rawPalette, 0, Math.Min(1024, rawPalette.Length)));
            var linearColors = ReadRgbaPalette(Slice(rawPalette, 0, Math.Min(1024, rawPalette.Length)));

            if (PaletteIsUsefulFor4Bpp(unswizzledColors))
            {
                variants.Add(new PaletteVariant4("unswizzled", unswizzledColors, true));
            }

            if (PaletteIsUsefulFor4Bpp(linearColors) && !ColorsEqual(linearColors, unswizzledColors))
            {
                variants.Add(new PaletteVariant4("linear", linearColors, true));
            }

            if (variants.Count == 0)
            {
                return null;
            }

            var maxSaturation = 0.0;
            foreach (var variant in variants)
            {
                if (variant.Banked)
                {
                    var bankCount = Math.Max(1, variant.Colors.Count / 16);
                    for (var bank = 0; bank < bankCount; bank++)
                    {
                        var sub = PaletteBank(variant.Colors, bank);
                        if (PaletteIsUseful16(sub))
                        {
                            maxSaturation = Math.Max(maxSaturation, PaletteMeanSaturation(sub));
                        }
                    }
                }
                else
                {
                    maxSaturation = Math.Max(maxSaturation, PaletteMeanSaturation(variant.Colors));
                }
            }

            return new ActivePalette4(resource.OuterIndex, resource.Meta.Name, resource.SortOffset, width, height, sourceKind, variants, maxSaturation);
        }

        private static ActivePalette4 BuildPalette4From16(ContainerResource resource, List<ColorInfo> colors, int width, int height, string sourceKind)
        {
            if (!PaletteIsUseful16(colors))
            {
                return null;
            }

            var variants = new List<PaletteVariant4>();
            variants.Add(new PaletteVariant4("direct16", colors, false));
            return new ActivePalette4(resource.OuterIndex, resource.Meta.Name, resource.SortOffset, width, height, sourceKind, variants, PaletteMeanSaturation(colors));
        }

        private static ActivePalette8 BuildPalette8From256(ContainerResource resource, byte[] rawPalette, int width, int height, string sourceKind)
        {
            return BuildPalette8FromColors(resource, DecodePalette256(Slice(rawPalette, 0, Math.Min(1024, rawPalette.Length))), width, height, sourceKind);
        }

        private static ActivePalette8 BuildPalette8FromColors(ContainerResource resource, List<ColorInfo> colors, int width, int height, string sourceKind)
        {
            if (!PaletteIsUsefulFor8Bpp(colors))
            {
                return null;
            }

            return new ActivePalette8(resource.OuterIndex, resource.Meta.Name, resource.SortOffset, colors, width, height, sourceKind, PaletteMeanSaturation(colors));
        }

        private static List<ColorInfo> TryHeaderPalette16(ContainerResource resource)
        {
            if (resource.Meta.Kind != "empty_descriptor")
            {
                return null;
            }

            if (resource.DecodeRaw.Length < 0x80 || resource.Meta.Field24 != 4)
            {
                return null;
            }

            var colors = ReadRgbaPalette(Slice(resource.DecodeRaw, 0x40, 0x40));
            return PaletteIsUseful16(colors) ? colors : null;
        }

        private static List<ColorInfo> TryImageHeaderPalette16(ContainerResource resource)
        {
            if (resource.DecodeRaw.Length < ResourceHeaderSize || resource.Meta.Field24 != 4)
            {
                return null;
            }

            var colors = ReadRgbaPalette(Slice(resource.DecodeRaw, 0x40, 0x40));
            return PaletteIsUseful16(colors) ? colors : null;
        }

        private static List<ColorInfo> TryDescriptorPaletteBlob(ContainerResource resource, byte[] raw)
        {
            var meta = resource.Meta;
            if (meta.TotalSize != ResourceHeaderSize)
            {
                return null;
            }

            var pixelBytes4 = meta.Width * meta.Height / 2;
            var pixelBytes8 = meta.Width * meta.Height;

            if (raw.Length < 1024 || raw.Length >= pixelBytes4 || raw.Length >= pixelBytes8)
            {
                return null;
            }

            var colors = DecodePalette256(Slice(raw, 0, 1024));
            if (PaletteIsUsefulFor4Bpp(colors) || PaletteIsUsefulFor8Bpp(colors))
            {
                return colors;
            }

            return null;
        }

        private static GrayImage TryExtractGrayImage(ContainerResource resource)
        {
            var meta = resource.Meta;
            if (meta == null)
            {
                return null;
            }

            if (meta.Kind.StartsWith("palette_", StringComparison.OrdinalIgnoreCase) || meta.Kind == "empty_descriptor")
            {
                return null;
            }

            var rawOffset = meta.HeaderOffset + ResourceHeaderSize;
            if (rawOffset > resource.DecodeRaw.Length)
            {
                return null;
            }

            var raw = Slice(resource.DecodeRaw, rawOffset, resource.DecodeRaw.Length - rawOffset);
            var width = meta.Width;
            var height = meta.Height;
            byte[] indices;
            string finalKind = meta.Kind;

            if (meta.Kind == "image_4bpp")
            {
                indices = UnswizzlePs2_4bppType2(raw, width, height);
                return new GrayImage(width, height, 4, finalKind, indices);
            }

            if (meta.Kind == "image_8bpp")
            {
                indices = UnswizzlePs2_8bpp(raw, width, height);
                return new GrayImage(width, height, 8, finalKind, indices);
            }

            if (meta.Kind == "image_4bpp_embedded_palette")
            {
                var pixelBytes = width * height / 2;
                var imageRaw = TryEmbeddedPalette4Bpp(raw, width, height);
                if (imageRaw == null)
                {
                    if (raw.Length < pixelBytes)
                    {
                        return null;
                    }

                    imageRaw = Slice(raw, 0, pixelBytes);
                }

                indices = UnswizzlePs2_4bppType2(imageRaw, width, height);
                return new GrayImage(width, height, 4, finalKind, indices, GetEmbeddedPalette4BppColors(raw, width, height));
            }

            if (meta.Kind == "image_8bpp_embedded_palette")
            {
                var pixelBytes = width * height;
                var imageRaw = TryEmbeddedPalette8Bpp(raw, width, height);
                if (imageRaw == null)
                {
                    if (raw.Length < pixelBytes)
                    {
                        return null;
                    }

                    imageRaw = Slice(raw, 0, pixelBytes);
                }

                indices = UnswizzlePs2_8bpp(imageRaw, width, height);
                return new GrayImage(width, height, 8, finalKind, indices, GetEmbeddedPalette8BppColors(raw, width, height));
            }

            if (meta.Kind == "image_4bpp_extra_tail")
            {
                var pixelBytes = width * height / 2;
                var declaredPayload = Math.Max(0, meta.TotalSize - ResourceHeaderSize);

                if (declaredPayload == 1024 && meta.Field24 == 0x40 && raw.Length > 1024)
                {
                    var dims = ChooseAttached4BppDimensions(width, height, raw.Length - 1024);
                    if (dims != null)
                    {
                        width = dims.Width;
                        height = dims.Height;
                        var attachedBytes = width * height / 2;
                        if (raw.Length < 1024 + attachedBytes)
                        {
                            return null;
                        }

                        var imageRaw = Slice(raw, 1024, attachedBytes);
                        indices = UnswizzlePs2_4bppType2(imageRaw, width, height);
                        return new GrayImage(width, height, 4, "image_4bpp_attached_palette_header", indices, GetBestPalette4Colors(Slice(raw, 0, 1024)));
                    }
                }

                var prefixed = TryPrefixedPaletteImage4Bpp(meta, raw);
                if (prefixed != null)
                {
                    indices = UnswizzlePs2_4bppType2(prefixed, width, height);
                    return new GrayImage(width, height, 4, "image_4bpp_prefixed_palette", indices, GetBestPalette4Colors(Slice(raw, 0, 1024)));
                }

                if (raw.Length < pixelBytes)
                {
                    return null;
                }

                indices = UnswizzlePs2_4bppType2(Slice(raw, 0, pixelBytes), width, height);
                return new GrayImage(width, height, 4, finalKind, indices);
            }

            if (meta.Kind == "image_8bpp_extra_tail")
            {
                var pixelBytes = width * height;
                var declaredPayload = Math.Max(0, meta.TotalSize - ResourceHeaderSize);

                if (declaredPayload == 1024 && meta.Field24 == 0x40 && raw.Length > 1024)
                {
                    var dims = ChooseAttached4BppDimensions(width, height, raw.Length - 1024);
                    if (dims != null)
                    {
                        width = dims.Width;
                        height = dims.Height;
                        var attachedBytes = width * height / 2;
                        if (raw.Length < 1024 + attachedBytes)
                        {
                            return null;
                        }

                        var imageRaw = Slice(raw, 1024, attachedBytes);
                        indices = UnswizzlePs2_4bppType2(imageRaw, width, height);
                        return new GrayImage(width, height, 4, "image_4bpp_attached_palette_header", indices, GetBestPalette4Colors(Slice(raw, 0, 1024)));
                    }
                }

                var prefixed = TryPrefixedPaletteImage8Bpp(meta, raw);
                if (prefixed != null)
                {
                    indices = UnswizzlePs2_8bpp(prefixed, width, height);
                    return new GrayImage(width, height, 8, "image_8bpp_prefixed_palette", indices, DecodePalette256(Slice(raw, 0, 1024)));
                }

                var imageRaw2 = TryEmbeddedPalette8Bpp(raw, width, height);
                if (imageRaw2 != null)
                {
                    indices = UnswizzlePs2_8bpp(imageRaw2, width, height);
                    return new GrayImage(width, height, 8, finalKind, indices, GetEmbeddedPalette8BppColors(raw, width, height));
                }

                if (raw.Length < pixelBytes)
                {
                    return null;
                }

                indices = UnswizzlePs2_8bpp(Slice(raw, 0, pixelBytes), width, height);
                return new GrayImage(width, height, 8, finalKind, indices);
            }

            return null;
        }

        private static byte[] TryEmbeddedPalette4Bpp(byte[] raw, int width, int height)
        {
            var pixelBytes = width * height / 2;
            if (raw.Length < pixelBytes + 1024)
            {
                return null;
            }

            var headPalette = DecodePalette256(Slice(raw, 0, 1024));
            if (PaletteIsUsefulFor4Bpp(headPalette) && raw.Length >= 1024 + pixelBytes)
            {
                return Slice(raw, 1024, pixelBytes);
            }

            var tailPalette = DecodePalette256(Slice(raw, raw.Length - 1024, 1024));
            if (PaletteIsUsefulFor4Bpp(tailPalette))
            {
                return Slice(raw, 0, pixelBytes);
            }

            return null;
        }

        private static List<ColorInfo> GetEmbeddedPalette4BppColors(byte[] raw, int width, int height)
        {
            var pixelBytes = width * height / 2;
            if (raw.Length < pixelBytes + 1024)
            {
                return null;
            }

            var headPalette = DecodePalette256(Slice(raw, 0, 1024));
            if (PaletteIsUsefulFor4Bpp(headPalette) && raw.Length >= 1024 + pixelBytes)
            {
                return GetBestPalette4Colors(headPalette);
            }

            var tailPalette = DecodePalette256(Slice(raw, raw.Length - 1024, 1024));
            if (PaletteIsUsefulFor4Bpp(tailPalette))
            {
                return GetBestPalette4Colors(tailPalette);
            }

            return null;
        }

        private static byte[] TryEmbeddedPalette8Bpp(byte[] raw, int width, int height)
        {
            var pixelBytes = width * height;
            if (raw.Length < pixelBytes + 1024)
            {
                return null;
            }

            var headPalette = DecodePalette256(Slice(raw, 0, 1024));
            if (PaletteIsUsefulFor8Bpp(headPalette) && raw.Length >= 1024 + pixelBytes)
            {
                return Slice(raw, 1024, pixelBytes);
            }

            var tailPalette = DecodePalette256(Slice(raw, raw.Length - 1024, 1024));
            if (PaletteIsUsefulFor8Bpp(tailPalette))
            {
                return Slice(raw, 0, pixelBytes);
            }

            return null;
        }

        private static List<ColorInfo> GetEmbeddedPalette8BppColors(byte[] raw, int width, int height)
        {
            var pixelBytes = width * height;
            if (raw.Length < pixelBytes + 1024)
            {
                return null;
            }

            var headPalette = DecodePalette256(Slice(raw, 0, 1024));
            if (PaletteIsUsefulFor8Bpp(headPalette) && raw.Length >= 1024 + pixelBytes)
            {
                return headPalette;
            }

            var tailPalette = DecodePalette256(Slice(raw, raw.Length - 1024, 1024));
            if (PaletteIsUsefulFor8Bpp(tailPalette))
            {
                return tailPalette;
            }

            return null;
        }

        private static List<ColorInfo> GetBestPalette4Colors(byte[] rawPalette)
        {
            return GetBestPalette4Colors(DecodePalette256(Slice(rawPalette, 0, Math.Min(1024, rawPalette.Length))));
        }

        private static List<ColorInfo> GetBestPalette4Colors(List<ColorInfo> colors)
        {
            if (!PaletteIsUsefulFor4Bpp(colors))
            {
                return null;
            }

            return PaletteBank(colors, BestPaletteBank(colors));
        }

        private static byte[] TryPrefixedPaletteImage4Bpp(ResourceMeta meta, byte[] raw)
        {
            var declaredPayload = Math.Max(0, meta.TotalSize - ResourceHeaderSize);
            var pixelBytes = meta.Width * meta.Height / 2;

            if (declaredPayload != 1024 || raw.Length < 1024 + pixelBytes)
            {
                return null;
            }

            var colors = DecodePalette256(Slice(raw, 0, 1024));
            if (!PaletteIsUsefulFor4Bpp(colors))
            {
                return null;
            }

            return Slice(raw, 1024, pixelBytes);
        }

        private static byte[] TryPrefixedPaletteImage8Bpp(ResourceMeta meta, byte[] raw)
        {
            var declaredPayload = Math.Max(0, meta.TotalSize - ResourceHeaderSize);
            var pixelBytes = meta.Width * meta.Height;

            if (declaredPayload != 1024 || raw.Length < 1024 + pixelBytes)
            {
                return null;
            }

            var colors = DecodePalette256(Slice(raw, 0, 1024));
            if (!PaletteIsUsefulFor8Bpp(colors))
            {
                return null;
            }

            return Slice(raw, 1024, pixelBytes);
        }

        private static SizeInfo ChooseAttached4BppDimensions(int width, int height, int remainingBytes)
        {
            var options = new List<SizeInfo>();
            AddAttachedCandidate(options, width, height, remainingBytes);
            AddAttachedCandidate(options, width * 2, height, remainingBytes);
            AddAttachedCandidate(options, width, height * 2, remainingBytes);
            AddAttachedCandidate(options, width * 2, height * 2, remainingBytes);

            if (options.Count == 0)
            {
                return null;
            }

            options.Sort(delegate (SizeInfo a, SizeInfo b)
            {
                var areaA = a.Width * a.Height;
                var areaB = b.Width * b.Height;
                if (areaA != areaB)
                {
                    return areaB.CompareTo(areaA);
                }

                var diffA = Math.Abs(a.Width - a.Height);
                var diffB = Math.Abs(b.Width - b.Height);
                return diffA.CompareTo(diffB);
            });

            return options[0];
        }

        private static void AddAttachedCandidate(List<SizeInfo> options, int width, int height, int remainingBytes)
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var pixelBytes = width * height / 2;
            if (pixelBytes <= remainingBytes)
            {
                options.Add(new SizeInfo(width, height));
            }
        }

        private static List<ColorInfo> DecodePalette256(byte[] raw)
        {
            return ReadRgbaPalette(UnswizzlePs2Palette32(raw));
        }

        private static byte[] UnswizzlePs2Palette32(byte[] raw)
        {
            var converted = new byte[raw.Length];
            var parts = raw.Length / 32;
            var position = 0;

            for (var part = 0; part < parts; part++)
            {
                for (var block = 0; block < 2; block++)
                {
                    for (var stripe = 0; stripe < 2; stripe++)
                    {
                        for (var color = 0; color < 8; color++)
                        {
                            var paletteIndex = part * 32 + block * 8 + stripe * 16 + color;
                            var paletteOffset = paletteIndex * 4;
                            if (paletteOffset + 4 > raw.Length || position + 4 > converted.Length)
                            {
                                continue;
                            }

                            Buffer.BlockCopy(raw, paletteOffset, converted, position, 4);
                            position += 4;
                        }
                    }
                }
            }

            return converted;
        }

        private static List<ColorInfo> ReadRgbaPalette(byte[] raw)
        {
            var colors = new List<ColorInfo>();

            for (var i = 0; i + 3 < raw.Length; i += 4)
            {
                var alpha = raw[i + 3] * 2;
                if (alpha > 255)
                {
                    alpha = 255;
                }

                colors.Add(new ColorInfo(raw[i], raw[i + 1], raw[i + 2], alpha));
            }

            return colors;
        }

        private static int BestPaletteBank(List<ColorInfo> colors)
        {
            var bestBank = 0;
            var bestNonBlack = -1;
            var bestUnique = -1;
            var bankCount = Math.Max(1, colors.Count / 16);

            for (var bank = 0; bank < bankCount; bank++)
            {
                var unique = 0;
                var nonBlack = 0;
                var seen = new HashSet<int>();

                foreach (var color in PaletteBank(colors, bank))
                {
                    if (seen.Add(color.ToInt32()))
                    {
                        unique++;
                    }

                    if (!(color.R == 0 && color.G == 0 && color.B == 0))
                    {
                        nonBlack++;
                    }
                }

                if (nonBlack > bestNonBlack || (nonBlack == bestNonBlack && unique > bestUnique))
                {
                    bestBank = bank;
                    bestNonBlack = nonBlack;
                    bestUnique = unique;
                }
            }

            return bestBank;
        }

        private static bool PaletteIsUsefulFor4Bpp(List<ColorInfo> colors)
        {
            var bank = BestPaletteBank(colors);
            var unique = 0;
            var nonBlack = 0;
            var seen = new HashSet<int>();

            foreach (var color in PaletteBank(colors, bank))
            {
                if (seen.Add(color.ToInt32()))
                {
                    unique++;
                }

                if (!(color.R == 0 && color.G == 0 && color.B == 0))
                {
                    nonBlack++;
                }
            }

            return unique >= 4 && nonBlack >= 4;
        }

        private static bool PaletteIsUsefulFor8Bpp(List<ColorInfo> colors)
        {
            var unique = 0;
            var nonBlack = 0;
            var seen = new HashSet<int>();

            foreach (var color in colors)
            {
                if (seen.Add(color.ToInt32()))
                {
                    unique++;
                }

                if (!(color.R == 0 && color.G == 0 && color.B == 0))
                {
                    nonBlack++;
                }
            }

            return unique >= 16 && nonBlack >= 8;
        }

        private static bool PaletteIsUseful16(List<ColorInfo> colors)
        {
            var unique = 0;
            var nonBlack = 0;
            var seen = new HashSet<int>();

            foreach (var color in colors)
            {
                if (seen.Add(color.ToInt32()))
                {
                    unique++;
                }

                if (!(color.R == 0 && color.G == 0 && color.B == 0))
                {
                    nonBlack++;
                }
            }

            return unique >= 4 && nonBlack >= 4;
        }

        private static double PaletteMeanSaturation(List<ColorInfo> colors)
        {
            if (colors.Count == 0)
            {
                return 0.0;
            }

            double total = 0.0;
            foreach (var color in colors)
            {
                total += Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B));
            }

            return total / colors.Count;
        }

        private static bool ColorsEqual(List<ColorInfo> left, List<ColorInfo> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            for (var i = 0; i < left.Count; i++)
            {
                if (left[i].ToInt32() != right[i].ToInt32())
                {
                    return false;
                }
            }

            return true;
        }

        private static List<ColorInfo> PaletteBank(List<ColorInfo> colors, int bank)
        {
            var start = bank * 16;
            var count = Math.Min(16, Math.Max(0, colors.Count - start));
            return colors.GetRange(start, count);
        }

        private static List<ActivePalette4> GetSameOuterPalette4Sources(ContainerResource imageResource, Dictionary<string, ActivePalette4> palette4Candidates)
        {
            var list = new List<ActivePalette4>();

            foreach (var source in palette4Candidates.Values)
            {
                if (source.OuterIndex == imageResource.OuterIndex)
                {
                    list.Add(source);
                }
            }

            list.Sort(delegate (ActivePalette4 a, ActivePalette4 b)
            {
                return a.SourceOffset.CompareTo(b.SourceOffset);
            });

            return list;
        }

        private static bool PaletteSourceIsNearImage(ActivePalette4 source, ContainerResource imageResource)
        {
            if (source.OuterIndex == imageResource.OuterIndex)
            {
                return true;
            }

            var distance = imageResource.SortOffset - source.SourceOffset;
            return distance >= 0 && distance <= 0x8000;
        }

        private static List<ActivePalette4> GetNearbyPalette4Sources(ContainerResource imageResource, List<string> recentPalette4Names, Dictionary<string, ActivePalette4> palette4Candidates)
        {
            var list = new List<ActivePalette4>();
            var seen = new HashSet<string>();

            for (var i = recentPalette4Names.Count - 1; i >= 0; i--)
            {
                ActivePalette4 source;
                if (!palette4Candidates.TryGetValue(recentPalette4Names[i], out source))
                {
                    continue;
                }

                if (seen.Contains(source.SourceName))
                {
                    continue;
                }

                if (!PaletteSourceIsNearImage(source, imageResource))
                {
                    continue;
                }

                seen.Add(source.SourceName);
                list.Add(source);
            }

            return list;
        }

        private static List<ActivePalette4> GetVariantPalette4Sources(ContainerResource imageResource, List<string> recentPalette4Names, Dictionary<string, ActivePalette4> palette4Candidates, ActivePalette4 fallbackSource)
        {
            var nearby = GetNearbyPalette4Sources(imageResource, recentPalette4Names, palette4Candidates);
            if (nearby.Count > 0)
            {
                return nearby;
            }

            var fallback = new List<ActivePalette4>();
            if (fallbackSource != null)
            {
                fallback.Add(fallbackSource);
            }

            return fallback;
        }

        private static List<ActivePalette4> GetSelectedPalette4Sources(ContainerResource imageResource, List<string> recentPalette4Names, Dictionary<string, ActivePalette4> palette4Candidates, ActivePalette4 fallbackSource)
        {
            var local = GetSameOuterPalette4Sources(imageResource, palette4Candidates);
            if (local.Count > 0)
            {
                return local;
            }

            return GetVariantPalette4Sources(imageResource, recentPalette4Names, palette4Candidates, fallbackSource);
        }

        private static double PaletteContinuity(List<ColorInfo> palette)
        {
            double continuity = 0.0;
            for (var i = 0; i < palette.Count - 1; i++)
            {
                var a = palette[i];
                var b = palette[i + 1];
                continuity += Math.Sqrt(
                    (a.R - b.R) * (a.R - b.R) +
                    (a.G - b.G) * (a.G - b.G) +
                    (a.B - b.B) * (a.B - b.B));
            }

            return continuity;
        }

        private static Palette4Score Score4BppChoice(byte[] indices, List<ColorInfo> palette)
        {
            var counts = new Dictionary<int, int>();
            var luminanceSum = 0.0;
            var saturationSum = 0.0;

            foreach (var idx in indices)
            {
                var color = idx < palette.Count ? palette[idx] : new ColorInfo(0, 0, 0, 255);
                var key = color.ToInt32();
                counts[key] = counts.ContainsKey(key) ? counts[key] + 1 : 1;
                luminanceSum += 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
                saturationSum += Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B));
            }

            var total = Math.Max(1, indices.Length);
            var entropy = 0.0;
            foreach (var pair in counts)
            {
                var prob = (double)pair.Value / total;
                entropy -= prob * (Math.Log(prob) / Math.Log(2.0));
            }

            var meanSat = saturationSum / total;
            var meanLum = luminanceSum / total;
            var variance = 0.0;
            foreach (var idx in indices)
            {
                var color = idx < palette.Count ? palette[idx] : new ColorInfo(0, 0, 0, 255);
                var lum = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
                variance += (lum - meanLum) * (lum - meanLum);
            }

            variance /= total;

            var continuity = PaletteContinuity(palette);
            var score = entropy * 1000.0 + variance * 0.35 - continuity * 0.55 - Math.Abs(meanSat - 60.0) * 4.0;

            if (entropy < 1.5)
            {
                score -= 1500.0;
            }

            if (counts.Count < 8)
            {
                score -= 600.0;
            }

            if (meanSat < 10.0)
            {
                score -= 1000.0;
            }

            if (meanSat > 120.0)
            {
                score -= (meanSat - 120.0) * 12.0;
            }

            return new Palette4Score(score, meanSat);
        }

        private static List<Palette4Choice> Enumerate4BppPaletteChoices(ActivePalette4 source, GrayImage image)
        {
            var choices = new List<Palette4Choice>();

            foreach (var variant in source.Variants)
            {
                if (variant.Banked)
                {
                    var bankCount = Math.Max(1, variant.Colors.Count / 16);
                    for (var bank = 0; bank < bankCount; bank++)
                    {
                        var sub = PaletteBank(variant.Colors, bank);
                        var unique = new HashSet<int>();
                        var nonBlack = 0;

                        foreach (var color in sub)
                        {
                            unique.Add(color.ToInt32());
                            if (!(color.R == 0 && color.G == 0 && color.B == 0))
                            {
                                nonBlack++;
                            }
                        }

                        if (unique.Count < 10 || nonBlack < 8)
                        {
                            continue;
                        }

                        var score = Score4BppChoice(image.Indices, sub);
                        choices.Add(new Palette4Choice(variant.ModeName, sub, bank, score.Score, score.MeanSaturation));
                    }
                }
                else
                {
                    var score = Score4BppChoice(image.Indices, variant.Colors);
                    choices.Add(new Palette4Choice(variant.ModeName, variant.Colors, 0, score.Score, score.MeanSaturation));
                }
            }

            var moderate = new List<Palette4Choice>();
            foreach (var choice in choices)
            {
                if (choice.MeanSaturation >= 10.0 && choice.MeanSaturation <= 120.0)
                {
                    moderate.Add(choice);
                }
            }

            var ranked = moderate.Count > 0 ? moderate : choices;
            ranked.Sort(delegate (Palette4Choice a, Palette4Choice b)
            {
                return b.Score.CompareTo(a.Score);
            });

            return ranked;
        }

        private static BestPaletteChoice ChooseBest4BppSource(List<ActivePalette4> sources, GrayImage image)
        {
            BestPaletteChoice best = null;
            double? bestScore = null;

            foreach (var source in sources)
            {
                var choices = Enumerate4BppPaletteChoices(source, image);
                if (choices.Count == 0)
                {
                    continue;
                }

                var choice = choices[0];
                if (bestScore == null || choice.Score > bestScore.Value)
                {
                    best = new BestPaletteChoice(source, choice);
                    bestScore = choice.Score;
                }
            }

            return best;
        }

        private static void Export4BppPaletteVariants(ActivePalette4 source, GrayImage image, string groupFolder, string imageStem)
        {
            var choices = Enumerate4BppPaletteChoices(source, image);
            var sourceStem = BuildPaletteStem(source.SourceName);

            foreach (var choice in choices)
            {
                var variantName = sourceStem;
                if (choice.ModeName == "direct16")
                {
                    variantName += ".png";
                }
                else
                {
                    variantName += "_b" + choice.Bank.ToString("D2");
                    if (!string.Equals(choice.ModeName, "unswizzled", StringComparison.OrdinalIgnoreCase))
                    {
                        variantName += "_alt";
                    }

                    variantName += ".png";
                }

                var path = Path.Combine(groupFolder, variantName);
                SaveColorPng(image, choice.Colors, path);
            }
        }

        private static byte[] UnswizzlePs2_8bpp(byte[] imageData, int width, int height)
        {
            var converted = new byte[width * height];

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var blockLocation = (y & (~0xF)) * width + (x & (~0xF)) * 2;
                    var swapSelector = (((y + 2) >> 2) & 0x1) * 4;
                    var posY = (((y & (~3)) >> 1) + (y & 1)) & 0x7;
                    var columnLocation = posY * width * 2 + ((x + swapSelector) & 0x7) * 4;
                    var byteNum = ((y >> 1) & 1) + ((x >> 2) & 2);
                    var swizzleId = blockLocation + columnLocation + byteNum;

                    if (swizzleId >= 0 && swizzleId < imageData.Length)
                    {
                        converted[y * width + x] = imageData[swizzleId];
                    }
                }
            }

            return converted;
        }

        private static byte[] UnswizzlePs2_4bppType2(byte[] imageData, int width, int height)
        {
            var unpacked = new byte[width * height];

            for (var i = 0; i < imageData.Length; i++)
            {
                var pixelIndex = i * 2;
                if (pixelIndex < unpacked.Length)
                {
                    unpacked[pixelIndex] = (byte)(imageData[i] & 0x0F);
                }

                if (pixelIndex + 1 < unpacked.Length)
                {
                    unpacked[pixelIndex + 1] = (byte)((imageData[i] >> 4) & 0x0F);
                }
            }

            return UnswizzlePs2_8bpp(unpacked, width, height);
        }

        private static void SaveGrayPng(GrayImage image, string outputPath)
        {
            using (var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb))
            {
                var rect = new Rectangle(0, 0, image.Width, image.Height);
                var data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);

                try
                {
                    var buffer = new byte[data.Stride * image.Height];
                    var index = 0;

                    for (var y = 0; y < image.Height; y++)
                    {
                        var rowOffset = y * data.Stride;
                        for (var x = 0; x < image.Width; x++)
                        {
                            var value = image.Indices[index++];
                            byte gray = (byte)(image.BitsPerPixel == 4 ? value * 16 : value);
                            var pixelOffset = rowOffset + x * 4;
                            buffer[pixelOffset + 0] = gray;
                            buffer[pixelOffset + 1] = gray;
                            buffer[pixelOffset + 2] = gray;
                            buffer[pixelOffset + 3] = 255;
                        }
                    }

                    Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }

                bitmap.Save(outputPath, ImageFormat.Png);
            }
        }

        private static void SaveColorPng(GrayImage image, List<ColorInfo> palette, string outputPath)
        {
            using (var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb))
            {
                var rect = new Rectangle(0, 0, image.Width, image.Height);
                var data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);

                try
                {
                    var buffer = new byte[data.Stride * image.Height];
                    var index = 0;

                    for (var y = 0; y < image.Height; y++)
                    {
                        var rowOffset = y * data.Stride;
                        for (var x = 0; x < image.Width; x++)
                        {
                            var paletteIndex = image.Indices[index++];
                            var color = paletteIndex < palette.Count ? palette[paletteIndex] : new ColorInfo(0, 0, 0, 255);
                            var pixelOffset = rowOffset + x * 4;
                            buffer[pixelOffset + 0] = (byte)color.B;
                            buffer[pixelOffset + 1] = (byte)color.G;
                            buffer[pixelOffset + 2] = (byte)color.R;
                            buffer[pixelOffset + 3] = (byte)color.A;
                        }
                    }

                    Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }

                bitmap.Save(outputPath, ImageFormat.Png);
            }
        }

        private static int FindFirstMagic(byte[] data, int start)
        {
            for (var i = start; i <= data.Length - ResourceMagicTag.Length; i++)
            {
                var matches = true;
                for (var j = 0; j < ResourceMagicTag.Length; j++)
                {
                    if (data[i + j] != ResourceMagicTag[j])
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    return i;
                }
            }

            return -1;
        }

        private static List<int> FindAllMagic(byte[] data)
        {
            var positions = new List<int>();
            var offset = 0;

            while (offset <= data.Length - ResourceMagicTag.Length)
            {
                var found = FindFirstMagic(data, offset);
                if (found < 0)
                {
                    break;
                }

                positions.Add(found);
                offset = found + 4;
            }

            return positions;
        }

        private static byte[] Slice(byte[] data, int offset, int length)
        {
            if (offset < 0 || length < 0 || offset + length > data.Length)
            {
                return new byte[0];
            }

            var buffer = new byte[length];
            Buffer.BlockCopy(data, offset, buffer, 0, length);
            return buffer;
        }

        private static uint ReadUInt32(byte[] data, int offset)
        {
            return BitConverter.ToUInt32(data, offset);
        }

        private static int ReadUInt16(byte[] data, int offset)
        {
            return BitConverter.ToUInt16(data, offset);
        }

        private static void ResetFolder(string folderPath)
        {
            if (Directory.Exists(folderPath))
            {
                Directory.Delete(folderPath, true);
            }

            Directory.CreateDirectory(folderPath);
        }

        public sealed class TextureExtractResult
        {
            public string OutputFolder { get; set; }
            public string OutputIdxPath { get; set; }
            public int TextureCount { get; set; }
            public int ProcessedFiles { get; set; }
            public int SkippedFiles { get; set; }
        }

        private sealed class ContainerCandidate
        {
            public string Name { get; set; }
            public int MagicAbsoluteOffset { get; set; }
            public int OuterIndex { get; set; }
        }

        private sealed class ContainerResource
        {
            public string Name { get; set; }
            public byte[] DecodeRaw { get; set; }
            public ResourceMeta Meta { get; set; }
            public int OuterIndex { get; set; }
            public int SortOffset { get; set; }
        }

        private sealed class ResourceMeta
        {
            public int Index { get; set; }
            public string Name { get; set; }
            public int HeaderOffset { get; set; }
            public int ResourceId { get; set; }
            public int TotalSize { get; set; }
            public int Width { get; set; }
            public int Height { get; set; }
            public uint Field1C { get; set; }
            public uint Field24 { get; set; }
            public string Kind { get; set; }
        }

        private sealed class GrayImage
        {
            public GrayImage(int width, int height, int bitsPerPixel, string kind, byte[] indices, List<ColorInfo> colors = null)
            {
                Width = width;
                Height = height;
                BitsPerPixel = bitsPerPixel;
                Kind = kind;
                Indices = indices;
                Colors = colors;
            }

            public int Width { get; private set; }
            public int Height { get; private set; }
            public int BitsPerPixel { get; private set; }
            public string Kind { get; private set; }
            public byte[] Indices { get; private set; }
            public List<ColorInfo> Colors { get; private set; }
        }

        private sealed class SizeInfo
        {
            public SizeInfo(int width, int height)
            {
                Width = width;
                Height = height;
            }

            public int Width { get; private set; }
            public int Height { get; private set; }
        }

        private sealed class ColorInfo
        {
            public ColorInfo(int r, int g, int b, int a)
            {
                R = r;
                G = g;
                B = b;
                A = a;
            }

            public int R { get; private set; }
            public int G { get; private set; }
            public int B { get; private set; }
            public int A { get; private set; }

            public int ToInt32()
            {
                return (A << 24) | (R << 16) | (G << 8) | B;
            }
        }

        private sealed class PaletteVariant4
        {
            public PaletteVariant4(string modeName, List<ColorInfo> colors, bool banked)
            {
                ModeName = modeName;
                Colors = colors;
                Banked = banked;
            }

            public string ModeName { get; private set; }
            public List<ColorInfo> Colors { get; private set; }
            public bool Banked { get; private set; }
        }

        private sealed class ActivePalette4
        {
            public ActivePalette4(int outerIndex, string sourceName, int sourceOffset, int width, int height, string sourceKind, List<PaletteVariant4> variants, double maxCandidateSaturation)
            {
                OuterIndex = outerIndex;
                SourceName = sourceName;
                SourceOffset = sourceOffset;
                Width = width;
                Height = height;
                SourceKind = sourceKind;
                Variants = variants;
                MaxCandidateSaturation = maxCandidateSaturation;
            }

            public int OuterIndex { get; private set; }
            public string SourceName { get; private set; }
            public int SourceOffset { get; private set; }
            public int Width { get; private set; }
            public int Height { get; private set; }
            public string SourceKind { get; private set; }
            public List<PaletteVariant4> Variants { get; private set; }
            public double MaxCandidateSaturation { get; private set; }
        }

        private sealed class ActivePalette8
        {
            public ActivePalette8(int outerIndex, string sourceName, int sourceOffset, List<ColorInfo> colors, int width, int height, string sourceKind, double meanSaturation)
            {
                OuterIndex = outerIndex;
                SourceName = sourceName;
                SourceOffset = sourceOffset;
                Colors = colors;
                Width = width;
                Height = height;
                SourceKind = sourceKind;
                MeanSaturation = meanSaturation;
            }

            public int OuterIndex { get; private set; }
            public string SourceName { get; private set; }
            public int SourceOffset { get; private set; }
            public List<ColorInfo> Colors { get; private set; }
            public int Width { get; private set; }
            public int Height { get; private set; }
            public string SourceKind { get; private set; }
            public double MeanSaturation { get; private set; }
        }

        private sealed class Palette4Choice
        {
            public Palette4Choice(string modeName, List<ColorInfo> colors, int bank, double score, double meanSaturation)
            {
                ModeName = modeName;
                Colors = colors;
                Bank = bank;
                Score = score;
                MeanSaturation = meanSaturation;
            }

            public string ModeName { get; private set; }
            public List<ColorInfo> Colors { get; private set; }
            public int Bank { get; private set; }
            public double Score { get; private set; }
            public double MeanSaturation { get; private set; }
        }

        private sealed class BestPaletteChoice
        {
            public BestPaletteChoice(ActivePalette4 source, Palette4Choice choice)
            {
                Source = source;
                Choice = choice;
            }

            public ActivePalette4 Source { get; private set; }
            public Palette4Choice Choice { get; private set; }
        }

        private sealed class Palette4Score
        {
            public Palette4Score(double score, double meanSaturation)
            {
                Score = score;
                MeanSaturation = meanSaturation;
            }

            public double Score { get; private set; }
            public double MeanSaturation { get; private set; }
        }
    }
}
