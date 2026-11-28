using System;
using System.Collections.Generic;
using System.IO;
using Esper.ESave;
using Esper.ESave.SavableObjects;
using Esper.ESave.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using UnityEngine;

namespace Tomorin
{
    public static class WorkshopSaves
    {
        public const int SlotCount = 8;
        public static bool HasSlot(int slot) => Exists(SlotKey(slot));
        public static FactorySave ReadSlot(int slot) => Read(SlotKey(slot));
        public static void WriteSlot(int slot, FactorySave save, bool replace = false) => Write(save, SlotKey(slot), replace);

        private static long SlotKey(int slot) => slot >= 0 && slot < SlotCount
            ? -1L - slot : throw new ArgumentOutOfRangeException(nameof(slot));

        private const string SnapshotKey = "workshop";
        private static readonly SnapshotBinder Binder = new();

        private sealed class SnapshotBinder : ISerializationBinder
        {
            public Type BindToType(string assemblyName, string typeName) => typeName switch
            {
                "workshop-file" when assemblyName == null => typeof(Dictionary<string, SavableObject>),
                "workshop-snapshot" when assemblyName == null => typeof(SavableData<string>),
                _ => throw new JsonSerializationException("Unknown workshop save data.")
            };

            public void BindToName(Type serializedType, out string assemblyName, out string typeName)
            {
                assemblyName = null;
                if (serializedType == typeof(Dictionary<string, SavableObject>))
                    typeName = "workshop-file";
                else if (serializedType == typeof(SavableData<string>))
                    typeName = "workshop-snapshot";
                else
                    throw new JsonSerializationException("Unknown workshop save data.");
            }
        }

        public static bool Exists(long size) => File.Exists(PathFor(size, ".esave")) ||
            File.Exists(PathFor(size, ".backup.esave")) || File.Exists(PathFor(size, "")) ||
            File.Exists(PathFor(size, "") + ".bak");

        private static string PathFor(long size, string suffix)
        {
            string directory = Application.persistentDataPath;
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-workshop-save-dir");
            if (index >= 0 && index + 1 < args.Length)
                directory = args[index + 1];
            return Path.Combine(directory, size < 0 ? $"save-slot-{-size}{suffix}.json" : $"workshop-{size}{suffix}.json");
        }

        public static FactorySave Read(long size)
        {
            string primary = PathFor(size, ".esave");
            string backup = PathFor(size, ".backup.esave");
            bool migrating = !File.Exists(primary) && !File.Exists(backup);
            if (migrating)
            {
                primary = PathFor(size, "");
                backup = primary + ".bak";
            }

            Exception error = null;
            foreach (string path in new[] { primary, backup })
            {
                if (!File.Exists(path))
                    continue;
                try
                {
                    string json = migrating ? File.ReadAllText(path) : ReadSnapshot(path);
                    FactorySave data = JsonUtility.FromJson<FactorySave>(json);
                    if (data == null || data.Version is < 1 or > FactorySave.CurrentVersion ||
                        (size > 0 && data.Mine.Total != size) || Array.IndexOf(FactorySimulation.Sizes, data.Mine.Total) < 0 ||
                        data.Devices == null || data.Returned == null || data.Mine.Target < FactorySimulation.Surface ||
                        data.Mine.Target >= data.Mine.Total || data.Mine.Scanned < data.Mine.Crushed || data.Mine.Drawn < data.Mine.Scanned ||
                        data.Mine.Drawn > data.Mine.Total || data.Mine.Tech < 1 || data.Mine.Tech > 3)
                        throw new InvalidDataException("存档内容无效。");
                    return data;
                }
                catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    error = exception;
                }
            }

            if (error != null)
                throw new InvalidDataException("无法读取此存档。", error);
            return null;
        }

        private static string ReadSnapshot(string path)
        {
            var file = Open(path);
            if (file.Load()?.state != SaveFileOperation.OperationState.Completed || !file.HasData(SnapshotKey))
                throw new InvalidDataException("存档无法读取。");
            try
            {
                return file.GetData<string>(SnapshotKey);
            }
            catch (InvalidCastException exception)
            {
                throw new InvalidDataException("存档内容无效。", exception);
            }
        }

        public static void Write(FactorySave snapshot) => Write(snapshot, snapshot.Mine.Total, false);

        private static void Write(FactorySave snapshot, long size, bool replace)
        {
            string target = PathFor(size, ".esave");
            string backup = PathFor(size, ".backup.esave");
            string staging = PathFor(size, ".writing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            try
            {
                var file = Open(staging);
                file.AddOrUpdateData(SnapshotKey, JsonUtility.ToJson(snapshot));
                if (file.Save()?.state != SaveFileOperation.OperationState.Completed)
                    throw new IOException("eSave 无法写入工坊进度。");
                if (File.Exists(target))
                    File.Replace(staging, target, replace ? null : backup);
                else
                    File.Move(staging, target);
                if (replace && File.Exists(backup))
                    File.Delete(backup);
            }
            finally
            {
                if (File.Exists(staging))
                    File.Delete(staging);
            }
        }

        private static SaveFile Open(string path)
        {
            var setup = new SaveFileSetupData
            {
                fileName = Path.GetFileNameWithoutExtension(path),
                filePath = Path.GetDirectoryName(Path.GetFullPath(path)),
                saveLocation = SaveFileSetupData.SaveLocation.PersistentDataPath,
                fileType = SaveFileSetupData.FileType.Json,
                addToStorage = false,
                backgroundTask = false,
                JsonBinder = Binder
            };
            return new SaveFile(setup, loadOnSetup: false);
        }
    }
}

