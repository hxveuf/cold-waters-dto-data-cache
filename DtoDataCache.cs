using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace ColdWatersDtoDataCache
{
    /// <summary>
    /// Experimental DTO cache. After the first successful load, the parsed
    /// ScriptableObject data is snapshotted into plain DTO containers. On the
    /// next scene load the arrays are rebuilt from the snapshot instead of
    /// parsing thousands of text lines again.
    ///
    /// Disabled by default: this trades safety for speed and is meant for
    /// measuring how much of the reload time is actually parsing.
    /// </summary>
    [BepInPlugin("com.yuyu.coldwaters.dtodatacache", "DTO Data Cache", "1.0.0")]
    public class DtoDataCache : BaseUnityPlugin
    {
        internal static ManualLogSource PluginLogger;
        internal static bool Enabled;
        internal static bool Verbose;

        private void Awake()
        {
            PluginLogger = Logger;

            ConfigEntry<bool> enabled = Config.Bind(
                "General",
                "Enabled",
                false,
                "Enable DTO snapshot caching of parsed database objects.");

            ConfigEntry<bool> verbose = Config.Bind(
                "General",
                "VerboseLog",
                false,
                "Log snapshot capture and restore events.");

            Enabled = enabled.Value;
            Verbose = verbose.Value;

            Harmony harmony = new Harmony("com.yuyu.coldwaters.dtodatacache");
            harmony.PatchAll();

            Logger.LogInfo("DTO Data Cache loaded. Enabled=" + Enabled +
                           ", Verbose=" + Verbose);
        }

        private void OnDestroy()
        {
            if (PluginLogger != null)
            {
                PluginLogger.LogInfo(
                    "DTO Data Cache stats: captures=" + DtoCache.Captures +
                    ", restores=" + DtoCache.Restores);
            }
        }

        internal static void LogVerbose(string message)
        {
            if (Verbose && PluginLogger != null)
            {
                PluginLogger.LogDebug(message);
            }
        }
    }

    internal sealed class ObjectSnapshot
    {
        public Type Type;
        public Dictionary<string, object> Fields;
    }

    internal sealed class ArraySnapshot
    {
        public Type ElementType;
        public object[] Items;
    }

    internal sealed class ListSnapshot
    {
        public Type ElementType;
        public object[] Items;
    }

    internal static class DtoCache
    {
        private const BindingFlags Flags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly string[] DataFieldNames =
        {
            "databaseshipdata",
            "databaseweapondata",
            "databasedepthchargedata",
            "databasesonardata",
            "databaseaircraftdata",
            "databasecountermeasuredata",
            "databasesubsystemsdata",
            "databaseradardata",
            "aerialSonobuoyID"
        };

        private static readonly Dictionary<string, FieldInfo> DataFields =
            new Dictionary<string, FieldInfo>();

        internal static Dictionary<string, object> Snapshot;
        internal static bool SnapshotReady;
        internal static int Captures;
        internal static int Restores;

        // These are set as side effects by ReadWeaponData(), not stored in Database.
        // DTO restore skips that coroutine, so they must be snapshotted separately.
        private static int capturedWakeBubbleId = -1;
        private static int capturedKnuckleId = -1;

        // Scene-instantiated Unity objects that would be destroyed on scene reload.
        // They are moved under a DontDestroyOnLoad container on capture and stay
        // there permanently so their references remain valid across any number of
        // main-menu reloads. Gameplay accesses them through Database references,
        // not through the parent transform.
        private static GameObject persistentRoot;
        private static readonly List<GameObject> adoptedObjects = new List<GameObject>();

        static DtoCache()
        {
            Type dbType = typeof(Database);
            foreach (string name in DataFieldNames)
            {
                FieldInfo field = dbType.GetField(name, Flags);
                if (field == null)
                {
                    DtoDataCache.PluginLogger?.LogWarning(
                        "Database field not found: " + name);
                    continue;
                }
                DataFields.Add(name, field);
            }
        }

        internal static IEnumerator EmptyEnumerator()
        {
            yield break;
        }

        internal static IEnumerator RestoreEnumerator()
        {
            Database db = TextParser.current == null ? null : TextParser.current.database;
            Restore(db);
            yield return null;
        }

        internal static void Capture(Database db)
        {
            if (db == null)
            {
                DtoDataCache.PluginLogger?.LogWarning("DTO capture skipped: Database is null");
                return;
            }

            LogCountermeasureSample("capture", db);
            CaptureSensorIds();

            Dictionary<string, object> snapshot = new Dictionary<string, object>();
            foreach (KeyValuePair<string, FieldInfo> pair in DataFields)
            {
                snapshot[pair.Key] = CaptureValue(pair.Value.GetValue(db));
            }

            Snapshot = snapshot;
            AdoptSceneObjects(db);
            Captures++;
            SnapshotReady = true;
            DtoDataCache.LogVerbose("DTO snapshot captured (" + snapshot.Count + " fields)");
        }

        private static void AdoptSceneObjects(Database db)
        {
            adoptedObjects.Clear();
            if (persistentRoot == null)
            {
                persistentRoot = new GameObject("DTO_PersistentObjects");
                UnityEngine.Object.DontDestroyOnLoad(persistentRoot);
            }

            CollectAdoptable(db, "databasecountermeasuredata", "countermeasureObject");
            CollectAdoptable(db, "databasedepthchargedata", "depthChargeObject");

            foreach (GameObject go in adoptedObjects)
            {
                if (go != null)
                {
                    go.transform.SetParent(persistentRoot.transform, false);
                }
            }
            DtoDataCache.PluginLogger?.LogInfo(
                "DTO moved " + adoptedObjects.Count + " scene objects to persistent root");
        }

        private static void CollectAdoptable(Database db, string arrayField, string objectField)
        {
            FieldInfo field;
            if (!DataFields.TryGetValue(arrayField, out field))
            {
                return;
            }
            Array arr = field.GetValue(db) as Array;
            if (arr == null)
            {
                return;
            }
            FieldInfo objField = arr.GetType().GetElementType().GetField(objectField, Flags);
            if (objField == null)
            {
                return;
            }
            foreach (object item in arr)
            {
                if (item == null)
                {
                    continue;
                }
                GameObject go = objField.GetValue(item) as GameObject;
                if (go != null && !adoptedObjects.Contains(go))
                {
                    adoptedObjects.Add(go);
                }
            }
        }

        internal static void Restore(Database db)
        {
            if (db == null || Snapshot == null)
            {
                return;
            }

            foreach (KeyValuePair<string, object> pair in Snapshot)
            {
                FieldInfo field;
                if (DataFields.TryGetValue(pair.Key, out field))
                {
                    field.SetValue(db, RestoreValue(pair.Value));
                }
            }

            // Adopted scene objects stay under the DontDestroyOnLoad root across
            // reloads. Do NOT reparent them to the fresh scene's prePlacedObjects:
            // that scene node is destroyed on the next reload, which would kill
            // the objects again. Gameplay reaches them via Database references,
            // not via the parent transform, so the persistent root is safe.
            LogCountermeasureSample("restore", db);
            RestoreSensorIds();

            Restores++;
            DtoDataCache.LogVerbose("DTO snapshot restored into new Database");

            if (Restores == 1)
            {
                DtoDataCache.PluginLogger?.LogInfo(
                    "DTO restored counts: ships=" + CountArray(db, "databaseshipdata") +
                    ", weapons=" + CountArray(db, "databaseweapondata") +
                    ", sonar=" + CountArray(db, "databasesonardata") +
                    ", radar=" + CountArray(db, "databaseradardata") +
                    ", aircraft=" + CountArray(db, "databaseaircraftdata") +
                    ", subsystems=" + CountList(db, "databasesubsystemsdata"));
            }
        }

        private static SensorManager GetSensorManager()
        {
            UIFunctions ui = UIFunctions.globaluifunctions;
            if (ui == null || ui.playerfunctions == null)
            {
                return null;
            }
            return ui.playerfunctions.sensormanager;
        }

        private static void CaptureSensorIds()
        {
            SensorManager sm = GetSensorManager();
            if (sm == null)
            {
                return;
            }
            capturedWakeBubbleId = sm.wakeBubbleId;
            capturedKnuckleId = sm.knuckleID;
            DtoDataCache.PluginLogger?.LogInfo(
                "DTO capture sensor ids: wakeBubbleId=" + capturedWakeBubbleId +
                ", knuckleID=" + capturedKnuckleId);
        }

        private static void RestoreSensorIds()
        {
            SensorManager sm = GetSensorManager();
            if (sm == null || capturedWakeBubbleId < 0)
            {
                return;
            }
            sm.wakeBubbleId = capturedWakeBubbleId;
            if (capturedKnuckleId >= 0)
            {
                sm.knuckleID = capturedKnuckleId;
            }
            DtoDataCache.PluginLogger?.LogInfo(
                "DTO restore sensor ids: wakeBubbleId=" + sm.wakeBubbleId +
                ", knuckleID=" + sm.knuckleID);
        }

        private static void LogCountermeasureSample(string stage, Database db)
        {
            FieldInfo field;
            if (db == null || !DataFields.TryGetValue("databasecountermeasuredata", out field))
            {
                return;
            }
            Array arr = field.GetValue(db) as Array;
            if (arr == null)
            {
                return;
            }
            Type itemType = arr.GetType().GetElementType();
            FieldInfo nameField = itemType.GetField("countermeasureName", Flags);
            FieldInfo lifeField = itemType.GetField("lifetime", Flags);
            FieldInfo dropField = itemType.GetField("wakeBubbleDropInterval", Flags);
            if (nameField == null || lifeField == null || dropField == null)
            {
                return;
            }
            for (int i = 0; i < arr.Length; i++)
            {
                object item = arr.GetValue(i);
                if (item == null || nameField.GetValue(item) == null)
                {
                    continue;
                }
                string name = nameField.GetValue(item).ToString();
                if (name != "WakeBubble" && name != "wakebubble")
                {
                    continue;
                }
                DtoDataCache.PluginLogger?.LogInfo(
                    "DTO " + stage + " WakeBubble id=" + i +
                    " lifetime=" + lifeField.GetValue(item) +
                    " dropInterval=" + dropField.GetValue(item));
                return;
            }
        }

        private static int CountArray(Database db, string fieldName)
        {
            FieldInfo field;
            if (db == null || !DataFields.TryGetValue(fieldName, out field))
            {
                return -1;
            }
            Array array = field.GetValue(db) as Array;
            return array == null ? -1 : array.Length;
        }

        private static int CountList(Database db, string fieldName)
        {
            FieldInfo field;
            if (db == null || !DataFields.TryGetValue(fieldName, out field))
            {
                return -1;
            }
            IList list = field.GetValue(db) as IList;
            return list == null ? -1 : list.Count;
        }

        private static object CaptureValue(object value)
        {
            if (value == null)
            {
                return null;
            }

            Type type = value.GetType();

            if (typeof(ScriptableObject).IsAssignableFrom(type))
            {
                return CaptureObject(value);
            }

            if (value is UnityEngine.Object)
            {
                return value;
            }

            if (type.IsArray)
            {
                Array source = (Array)value;
                object[] items = new object[source.Length];
                for (int i = 0; i < source.Length; i++)
                {
                    items[i] = CaptureValue(source.GetValue(i));
                }
                return new ArraySnapshot
                {
                    ElementType = type.GetElementType(),
                    Items = items
                };
            }

            if (IsGenericList(type))
            {
                IList source = (IList)value;
                object[] items = new object[source.Count];
                for (int i = 0; i < source.Count; i++)
                {
                    items[i] = CaptureValue(source[i]);
                }
                return new ListSnapshot
                {
                    ElementType = type.GetGenericArguments()[0],
                    Items = items
                };
            }

            return value;
        }

        private static object RestoreValue(object value)
        {
            ObjectSnapshot objectSnapshot = value as ObjectSnapshot;
            if (objectSnapshot != null)
            {
                return RestoreObject(objectSnapshot);
            }

            ArraySnapshot arraySnapshot = value as ArraySnapshot;
            if (arraySnapshot != null)
            {
                Array copy = Array.CreateInstance(arraySnapshot.ElementType, arraySnapshot.Items.Length);
                for (int i = 0; i < arraySnapshot.Items.Length; i++)
                {
                    copy.SetValue(RestoreValue(arraySnapshot.Items[i]), i);
                }
                return copy;
            }

            ListSnapshot listSnapshot = value as ListSnapshot;
            if (listSnapshot != null)
            {
                Type listType = typeof(List<>).MakeGenericType(listSnapshot.ElementType);
                IList copy = (IList)Activator.CreateInstance(listType);
                for (int i = 0; i < listSnapshot.Items.Length; i++)
                {
                    copy.Add(RestoreValue(listSnapshot.Items[i]));
                }
                return copy;
            }

            return value;
        }

        private static ObjectSnapshot CaptureObject(object obj)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            foreach (FieldInfo field in obj.GetType().GetFields(Flags))
            {
                if (field.IsStatic || field.IsLiteral)
                {
                    continue;
                }
                fields[field.Name] = CaptureValue(field.GetValue(obj));
            }

            return new ObjectSnapshot
            {
                Type = obj.GetType(),
                Fields = fields
            };
        }

        private static object RestoreObject(ObjectSnapshot snapshot)
        {
            object obj = ScriptableObject.CreateInstance(snapshot.Type);
            foreach (KeyValuePair<string, object> pair in snapshot.Fields)
            {
                FieldInfo field = snapshot.Type.GetField(pair.Key, Flags);
                if (field != null && !field.IsLiteral && !field.IsStatic)
                {
                    field.SetValue(obj, RestoreValue(pair.Value));
                }
            }
            return obj;
        }

        private static bool IsGenericList(Type type)
        {
            return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);
        }
    }

    internal sealed class SnapshotEnumerator : IEnumerator
    {
        private readonly IEnumerator inner;
        private Action onComplete;

        internal SnapshotEnumerator(IEnumerator inner, Action onComplete)
        {
            this.inner = inner;
            this.onComplete = onComplete;
        }

        public object Current
        {
            get { return inner.Current; }
        }

        public bool MoveNext()
        {
            bool more = inner.MoveNext();
            if (!more && onComplete != null)
            {
                Action callback = onComplete;
                onComplete = null;
                callback();
            }
            return more;
        }

        public void Reset()
        {
            inner.Reset();
        }
    }

    [HarmonyPatch(typeof(LevelLoadManager), "LoadScreen")]
    internal static class Patch_LoadScreen
    {
        private static bool Prefix(Dictionary<string, IEnumerator> coroutines)
        {
            if (!DtoDataCache.Enabled || !DtoCache.SnapshotReady || coroutines == null)
            {
                return true;
            }

            // 只保留 "Missions"（ReadBriefingData）：它写 missionmanager.briefing* 等字段，
            // 不在 Database 内、DTO 快照不覆盖，跳过会让任务简报参数停在场景默认值。
            // 其余协程要么被 DTO 快照覆盖（Sensors/Weapon/Vessels/Aircraft/Systems），
            // 要么只是校验/初始化（Initialising/Pre-Launch Check），跳过是安全的。
            // aircraft/subsystems 若保留会重建数据库数组、覆盖 DTO 快照，故必须跳过。
            string skipKeys = "|Sensors|Weapon File|Aircraft|Systems|Vessels|Pre-Launch Check|Initialising|";
            var toRemove = new System.Collections.Generic.List<string>();
            foreach (string k in coroutines.Keys)
            {
                if (skipKeys.IndexOf("|" + k + "|", System.StringComparison.Ordinal) >= 0)
                {
                    toRemove.Add(k);
                }
            }
            foreach (string k in toRemove)
            {
                coroutines.Remove(k);
            }
            coroutines.Add("DTO Restore", DtoCache.RestoreEnumerator());
            DtoDataCache.PluginLogger?.LogInfo(
                "DTO restore injected; kept " + coroutines.Count + " native coroutine(s) (Missions)");
            return true;
        }

        private static void Postfix(ref IEnumerator __result)
        {
            if (!DtoDataCache.Enabled || DtoCache.SnapshotReady)
            {
                return;
            }

            __result = new SnapshotEnumerator(
                __result,
                () => DtoCache.Capture(
                    TextParser.current == null ? null : TextParser.current.database));
        }
    }
}
