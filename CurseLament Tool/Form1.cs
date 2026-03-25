using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Windows.Forms;

namespace CurseLament_Tool
{
    public partial class Form1 : Form
    {
        private static readonly byte[] Magic = { 0x27, 0x49, 0x73, 0x82 };
        private const int ContainerHeaderSize = 0x10;
        private const int HeaderSize = 0x800;
        private const int BufferSize = 4 * 1024 * 1024;

        private BackgroundWorker extractWorker;
        private BackgroundWorker rebuildWorker;
        private BackgroundWorker textureExtractWorker;

        private string extractInputPath = string.Empty;
        private string extractOutputFolder = string.Empty;
        private string extractIdxPath = string.Empty;

        private string rebuildIdxPath = string.Empty;
        private string rebuildOutputPath = string.Empty;
        private List<string> rebuildFiles = new List<string>();

        private string[] textureInputFiles = new string[0];

        public Form1()
        {
            InitializeComponent();
        }

        private void button1_Click(object sender, EventArgs e)
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "Select FILEDATA.BIN";
                dialog.Filter = "FILEDATA.BIN|FILEDATA.BIN";
                dialog.CheckFileExists = true;

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                if (!File.Exists(dialog.FileName))
                {
                    ShowError("Invalid file.");
                    return;
                }

                if (!string.Equals(Path.GetFileName(dialog.FileName), "FILEDATA.BIN", StringComparison.OrdinalIgnoreCase))
                {
                    ShowError("Select FILEDATA.BIN.");
                    return;
                }

                var folder = Path.Combine(
                    Path.GetDirectoryName(dialog.FileName) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(dialog.FileName));

                extractInputPath = dialog.FileName;
                extractOutputFolder = folder;
                extractIdxPath = folder + ".idx";

                SetButtonsEnabled(false);
                extractWorker = new BackgroundWorker();
                extractWorker.DoWork += extractWorker_DoWork;
                extractWorker.RunWorkerCompleted += extractWorker_RunWorkerCompleted;
                extractWorker.RunWorkerAsync();
            }
        }

        private void button2_Click(object sender, EventArgs e)
        {
            using (var openDialog = new OpenFileDialog())
            {
                openDialog.Title = "Select IDX file";
                openDialog.Filter = "IDX files (*.idx)|*.idx|All files (*.*)|*.*";
                openDialog.CheckFileExists = true;

                if (openDialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                if (!File.Exists(openDialog.FileName))
                {
                    ShowError("Invalid IDX file.");
                    return;
                }

                List<string> files;

                try
                {
                    files = ReadIdxFile(openDialog.FileName);
                }
                catch
                {
                    ShowError("Invalid IDX file.");
                    return;
                }

                rebuildIdxPath = openDialog.FileName;
                rebuildOutputPath = Path.Combine(
                    Path.GetDirectoryName(openDialog.FileName) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(openDialog.FileName) + "_new.bin");
                rebuildFiles = files;

                SetButtonsEnabled(false);
                rebuildWorker = new BackgroundWorker();
                rebuildWorker.DoWork += rebuildWorker_DoWork;
                rebuildWorker.RunWorkerCompleted += rebuildWorker_RunWorkerCompleted;
                rebuildWorker.RunWorkerAsync();
            }
        }

        private void extractWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            ExtractFiledata();
        }

        private void extractWorker_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            SetButtonsEnabled(true);

            if (e.Error != null)
            {
                ShowError("Extraction failed.");
                return;
            }

            MessageBox.Show(this, "Extraction completed.", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void rebuildWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            RebuildFiledata();
        }

        private void rebuildWorker_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            SetButtonsEnabled(true);

            if (e.Error != null)
            {
                ShowError("Rebuild failed.");
                return;
            }

            MessageBox.Show(this, "Rebuild completed.", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ExtractFiledata()
        {
            ResetFolder(extractOutputFolder);

            var idxLines = new List<string>();
            var folderName = Path.GetFileName(extractOutputFolder);
            var fileIndex = 0;

            using (var input = new FileStream(extractInputPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var headerLength = (int)Math.Min(HeaderSize, input.Length);
                var headerPath = Path.Combine(extractOutputFolder, "header.bin");

                SavePart(input, 0, headerLength, headerPath);
                idxLines.Add(Path.Combine(folderName, "header.bin"));

                long currentOffset = headerLength;
                long searchOffset = headerLength;

                while (currentOffset < input.Length)
                {
                    var magicOffset = FindNextMagic(input, searchOffset);

                    if (magicOffset < 0)
                    {
                        if (currentOffset < input.Length)
                        {
                            var nullName = "NULL_" + fileIndex.ToString("D4") + ".bin";
                            var nullPath = Path.Combine(extractOutputFolder, nullName);
                            SavePart(input, currentOffset, input.Length - currentOffset, nullPath);
                            idxLines.Add(Path.Combine(folderName, nullName));
                            fileIndex++;
                        }

                        break;
                    }

                    uint containerSize;
                    if (!TryReadSize(input, magicOffset, out containerSize))
                    {
                        searchOffset = magicOffset + 4;
                        continue;
                    }

                    if (magicOffset > currentOffset)
                    {
                        var nullName = "NULL_" + fileIndex.ToString("D4") + ".bin";
                        var nullPath = Path.Combine(extractOutputFolder, nullName);
                        SavePart(input, currentOffset, magicOffset - currentOffset, nullPath);
                        idxLines.Add(Path.Combine(folderName, nullName));
                        fileIndex++;
                    }

                    var containerName = fileIndex.ToString("D4") + ".bin";
                    var containerPath = Path.Combine(extractOutputFolder, containerName);
                    SavePart(input, magicOffset + ContainerHeaderSize, containerSize - ContainerHeaderSize, containerPath);
                    idxLines.Add(Path.Combine(folderName, containerName));

                    fileIndex++;
                    currentOffset = magicOffset + containerSize;
                    searchOffset = currentOffset;
                }
            }

            var linesToWrite = new List<string>();
            linesToWrite.Add(idxLines.Count.ToString());
            linesToWrite.AddRange(idxLines);
            File.WriteAllLines(extractIdxPath, linesToWrite);
        }

        private void RebuildFiledata()
        {
            var idxFolder = Path.GetDirectoryName(rebuildIdxPath) ?? string.Empty;

            using (var output = new FileStream(rebuildOutputPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                foreach (var relativePath in rebuildFiles)
                {
                    var fullPath = Path.GetFullPath(Path.Combine(idxFolder, relativePath));

                    if (!File.Exists(fullPath))
                    {
                        throw new FileNotFoundException();
                    }

                    using (var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (NeedsContainerHeader(relativePath))
                        {
                            WriteContainerHeader(output, input.Length + ContainerHeaderSize);
                        }

                        CopyBytes(input, output, input.Length);
                    }
                }
            }
        }

        private static List<string> ReadIdxFile(string idxPath)
        {
            var allLines = File.ReadAllLines(idxPath);
            var lines = new List<string>();

            foreach (var line in allLines)
            {
                var text = line.Trim();
                if (text.Length > 0)
                {
                    lines.Add(text);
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

        private static void ResetFolder(string folderPath)
        {
            if (Directory.Exists(folderPath))
            {
                Directory.Delete(folderPath, true);
            }

            Directory.CreateDirectory(folderPath);
        }

        private static bool TryReadSize(FileStream stream, long offset, out uint size)
        {
            size = 0;

            if (offset < 0 || offset + 12 > stream.Length)
            {
                return false;
            }

            var buffer = new byte[12];
            stream.Position = offset;

            if (stream.Read(buffer, 0, buffer.Length) != buffer.Length)
            {
                return false;
            }

            if (!IsMagic(buffer, 0))
            {
                return false;
            }

            size = BitConverter.ToUInt32(buffer, 8);

            if (size < ContainerHeaderSize || offset + size > stream.Length)
            {
                size = 0;
                return false;
            }

            return true;
        }

        private static long FindNextMagic(FileStream stream, long startOffset)
        {
            if (startOffset >= stream.Length)
            {
                return -1;
            }

            var buffer = new byte[BufferSize];
            var tail = new byte[Magic.Length - 1];
            var tailSize = 0;
            long currentOffset = startOffset;

            stream.Position = startOffset;

            while (currentOffset < stream.Length)
            {
                var bytesToRead = (int)Math.Min(buffer.Length, stream.Length - currentOffset);
                var bytesRead = stream.Read(buffer, 0, bytesToRead);

                if (bytesRead <= 0)
                {
                    break;
                }

                var temp = new byte[tailSize + bytesRead];

                if (tailSize > 0)
                {
                    Buffer.BlockCopy(tail, 0, temp, 0, tailSize);
                }

                Buffer.BlockCopy(buffer, 0, temp, tailSize, bytesRead);

                for (var i = 0; i <= temp.Length - Magic.Length; i++)
                {
                    if (IsMagic(temp, i))
                    {
                        return currentOffset - tailSize + i;
                    }
                }

                tailSize = Math.Min(Magic.Length - 1, temp.Length);
                Buffer.BlockCopy(temp, temp.Length - tailSize, tail, 0, tailSize);
                currentOffset += bytesRead;
            }

            return -1;
        }

        private static bool IsMagic(byte[] buffer, int offset)
        {
            for (var i = 0; i < Magic.Length; i++)
            {
                if (buffer[offset + i] != Magic[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static bool NeedsContainerHeader(string relativePath)
        {
            var name = Path.GetFileName(relativePath);

            if (string.Equals(name, "header.bin", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (name.StartsWith("NULL_", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        private static void WriteContainerHeader(FileStream output, long totalSize)
        {
            var header = new byte[ContainerHeaderSize];
            Buffer.BlockCopy(Magic, 0, header, 0, Magic.Length);
            Buffer.BlockCopy(BitConverter.GetBytes((uint)totalSize), 0, header, 8, 4);
            output.Write(header, 0, header.Length);
        }

        private static void SavePart(FileStream input, long offset, long size, string outputPath)
        {
            using (var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                input.Position = offset;
                CopyBytes(input, output, size);
            }
        }

        private static void CopyBytes(FileStream input, FileStream output, long size)
        {
            var buffer = new byte[BufferSize];
            long remaining = size;

            while (remaining > 0)
            {
                var toRead = (int)Math.Min(buffer.Length, remaining);
                var bytesRead = input.Read(buffer, 0, toRead);

                if (bytesRead <= 0)
                {
                    throw new EndOfStreamException();
                }

                output.Write(buffer, 0, bytesRead);
                remaining -= bytesRead;
            }
        }

        private void SetButtonsEnabled(bool enabled)
        {
            button1.Enabled = enabled;
            button2.Enabled = enabled;
            button3.Enabled = enabled;
            button4.Enabled = enabled;
        }

        private void ShowError(string message)
        {
            MessageBox.Show(this, message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void button3_Click(object sender, EventArgs e)
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "Select BIN files";
                dialog.Filter = "BIN files (*.bin)|*.bin";
                dialog.CheckFileExists = true;
                dialog.Multiselect = true;

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                if (dialog.FileNames == null || dialog.FileNames.Length == 0)
                {
                    ShowError("Invalid files.");
                    return;
                }

                var baseFolder = Path.GetDirectoryName(dialog.FileNames[0]) ?? string.Empty;
                foreach (var filePath in dialog.FileNames)
                {
                    if (!File.Exists(filePath))
                    {
                        ShowError("Invalid files.");
                        return;
                    }

                    if (!string.Equals(Path.GetDirectoryName(filePath) ?? string.Empty, baseFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        ShowError("Select files from one folder.");
                        return;
                    }
                }

                textureInputFiles = dialog.FileNames;

                SetButtonsEnabled(false);
                textureExtractWorker = new BackgroundWorker();
                textureExtractWorker.DoWork += textureExtractWorker_DoWork;
                textureExtractWorker.RunWorkerCompleted += textureExtractWorker_RunWorkerCompleted;
                textureExtractWorker.RunWorkerAsync();
            }
        }

        private void button4_Click(object sender, EventArgs e)
        {
            ShowError("Not available yet.");
        }

        private void textureExtractWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            TextureExtractor.ExtractFromFiles(textureInputFiles);
        }

        private void textureExtractWorker_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            SetButtonsEnabled(true);

            if (e.Error != null)
            {
                ShowError("Texture extraction failed.");
                return;
            }

            MessageBox.Show(this, "Texture extraction completed.", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
