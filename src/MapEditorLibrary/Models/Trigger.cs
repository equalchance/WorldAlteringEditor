using MapEditorLibrary.CCEngine;
using MapEditorLibrary.Misc;
using MapEditorLibrary.Models.Enums;
using Microsoft.Xna.Framework;
using Rampastring.Tools;
using System.Windows.Forms;

namespace MapEditorLibrary.Models;

/// <summary>
/// A map trigger.
/// </summary>
public class Trigger : IIDContainer
{
    public static NamedColor[] SupportedColors => NamedColors.GenericSupportedNamedColors;

    public Trigger(string id) { ID = id; }

    public string GetInternalID() => ID;
    public void SetInternalID(string id) => ID = id;

    public string ID { get; private set; }

    public HouseType HouseType { get; set; }

    /// <summary>
    /// The name of the trigger's HouseType as loaded from the map.
    /// Should not be used for anything after the map has been loaded.
    /// </summary>
    public string LoadedHouseTypeName { get; private set; }

    /// <summary>
    /// The linked trigger ID loaded from the map.
    /// Do not use post map loading.
    /// </summary>
    public string LinkedTriggerId { get; set; } = Constants.NoneValue2;
    public Trigger LinkedTrigger { get; set; }
    public string Name { get; set; }
    public bool Disabled { get; set; }
    public bool Easy { get; set; } = true;
    public bool Normal { get; set; } = true;
    public bool Hard { get; set; } = true;
    public bool Transferable { get; set; } = false;

    public List<TriggerCondition> Conditions { get; private set; } = new List<TriggerCondition>();
    public List<TriggerAction> Actions { get; private set; } = new List<TriggerAction>();


    private string _editorColor;
    /// <summary>
    /// Editor-only. The color of the trigger in the UI.
    /// If null, the trigger should be displayed with the default UI text color.
    /// </summary>
    public string EditorColor
    {
        get => _editorColor;
        set
        {
            _editorColor = value;

            if (_editorColor != null)
            {
                int index = Array.FindIndex(SupportedColors, c => c.Name == value);
                if (index > -1)
                {
                    XNAColor = SupportedColors[index].Value;
                }
                else
                {
                    // Only allow assigning colors that actually exist in the color table
                    _editorColor = null;
                }
            }
                
        }
    }

    public Color XNAColor;

    /// <summary>
    /// Creates and returns a deep clone of this trigger.
    /// </summary>
    /// <param name="uniqueId">The unique ID of the new trigger.</param>
    public Trigger Clone(string uniqueId)
    {
        Trigger clone = (Trigger)MemberwiseClone();
        clone.ID = uniqueId;
        clone.Name = Helpers.GetNameForClone(Name);

        // Deep clone the events and actions

        clone.Conditions = new List<TriggerCondition>(Conditions.Capacity);
        foreach (var condition in Conditions)
        {
            clone.Conditions.Add(condition.DoClone());
        }

        clone.Actions = new List<TriggerAction>(Actions.Capacity);
        foreach (var action in Actions)
        {
            clone.Actions.Add(action.DoClone());
        }

        return clone;
    }

    public void WriteToIniFile(IniFile iniFile, EditorConfig editorConfig)
    {
        // Write entry to [Triggers]
        string linkedTriggerId = LinkedTrigger == null ? Constants.NoneValue1 : LinkedTrigger.ID;
        string owner = HouseType != null ? HouseType.ININame : Constants.NoneValue1;
        iniFile.SetStringValue("Triggers", ID,
            $"{owner},{linkedTriggerId},{Name}," +
            $"{Helpers.BoolToIntString(Disabled)}," +
            $"{Helpers.BoolToIntString(Easy)},{Helpers.BoolToIntString(Normal)},{Helpers.BoolToIntString(Hard)},{Helpers.BoolToIntString(Transferable)}");

        // Write entry to [Events]
        var conditionDataString = new ExtendedStringBuilder(true, ',');
        conditionDataString.Append(Conditions.Count);
        foreach (var condition in Conditions)
        {
            conditionDataString.Append(condition.ConditionIndex);
            for (int i = 0; i < TriggerCondition.DEF_PARAM_COUNT; i++)
                conditionDataString.Append(condition.ParamToString(i));

            var triggerEventType = editorConfig.TriggerEventTypes[condition.ConditionIndex];
            for (int i = 0; i < triggerEventType.AdditionalParams; i++)
            {
                conditionDataString.Append(condition.ParamToString(TriggerCondition.DEF_PARAM_COUNT + i));
            }
        }

        iniFile.SetStringValue("Events", ID, conditionDataString.ToString());

        // Write entry to [Actions]
        var actionDataString = new ExtendedStringBuilder(true, ',');
        actionDataString.Append(Actions.Count);
        foreach (var action in Actions)
        {
            actionDataString.Append(action.ActionIndex);
            for (int i = 0; i < TriggerAction.PARAM_COUNT - 1; i++)
                actionDataString.Append(action.ParamToString(i));

            // Special handling for param #6 because Westwood <3
            int specialIndex = TriggerAction.PARAM_COUNT - 1;

            if (editorConfig.TriggerActionTypes.TryGetValue(action.ActionIndex, out var triggerActionType))
            {
                if (triggerActionType.Parameters[specialIndex].TriggerParamType != TriggerParamType.Unused)
                {
                    // If P7Type has been explicitly defined, write it as normal
                    actionDataString.Append(action.ParamToString(specialIndex));
                }
                else
                {
                    // Otherwise we need to write P7 as 'A' as it signifies waypoint 0.
                    actionDataString.Append("A");
                }
            }
            else
            {
                // Unknown trigger action type, do not modify P7
                actionDataString.Append(action.ParamToString(6));
            }
        }

        iniFile.SetStringValue("Actions", ID, actionDataString.ToString());

        // Write entry to [EditorTriggerInfo]
        if (EditorColor != null)
            iniFile.SetStringValue("EditorTriggerInfo", ID, EditorColor);
    }

    public void ParseEditorInfo(IniFile iniFile)
    {
        EditorColor = iniFile.GetStringValue("EditorTriggerInfo", ID, null);
    }

    public void ParseConditions(string data, EditorConfig editorConfig)
    {
        if (string.IsNullOrWhiteSpace(data))
            return;

        string[] dataArray = data.Split(',');

        int eventCount = Conversions.IntFromString(dataArray[0], -1);
        // TI: validate the complete record before changing the trigger.
        var parsed = new List<TriggerCondition>();
        int startIndex = 1;
        INIConfigException Invalid() => new($"Trigger {ID} has an invalid [Events] entry at field {startIndex + 1}. Check the event count and parameters.");

        if (eventCount < 0)
            throw Invalid();
        for (int i = 0; i < eventCount; i++)
        {
            if (startIndex >= dataArray.Length)
                throw Invalid();
            int index = Conversions.IntFromString(dataArray[startIndex], -1);
            if (!editorConfig.TriggerEventTypes.TryGetValue(index, out var type))
                throw new INIConfigException($"Trigger {ID} uses event {index}, which is missing from the editor config.");
            int extra = type.AdditionalParams;
            if (extra < 0 || extra > TriggerCondition.MAX_PARAM_COUNT - TriggerCondition.DEF_PARAM_COUNT)
                throw Invalid();
            parsed.Add(TriggerCondition.ParseFromArray(dataArray, startIndex, extra) ?? throw Invalid());
            startIndex += TriggerCondition.DEF_PARAM_COUNT + extra + 1;
        }
        if (startIndex != dataArray.Length)
            throw Invalid();
        Conditions.AddRange(parsed);
    }

    public void ParseActions(string data)
    {
        if (string.IsNullOrWhiteSpace(data))
            return;

        string[] dataArray = data.Split(',');

        int actionCount = Conversions.IntFromString(dataArray[0], -1);
        if (actionCount < 0)
            return;

        int startIndex = 1;
        for (int i = 0; i < actionCount; i++)
        {
            var triggerAction = TriggerAction.ParseFromArray(dataArray, startIndex);
            if (triggerAction == null)
                return;

            startIndex += TriggerAction.INI_VALUE_COUNT;
            Actions.Add(triggerAction);
        }
    }

    /// <summary>
    /// Parses and creates a trigger instance from a trigger data line
    /// in a Tiberian Sun / Red Alert 2 map file.
    /// </summary>
    /// <param name="id">The ID of the trigger.</param>
    /// <param name="data">The data line.</param>
    /// <returns>A Trigger instance if the parsing succeeds, otherwise null.</returns>
    public static Trigger ParseTrigger(string id, string data)
    {
        // [Triggers]
        // ID=HOUSE,LINKED_TRIGGER,NAME,DISABLED,EASY,NORMAL,HARD,REPEATING
        // https://modenc.renegadeprojects.com/Triggers
        // the 'REPEATING' field here is unused by the game, so we ignore it

        string[] parts = data.Split(',');
        if (parts.Length < 8)
            return null;

        return new Trigger(id)
        {
            LoadedHouseTypeName = parts[0],
            LinkedTriggerId = parts[1],
            Name = parts[2],
            Disabled = Conversions.BooleanFromString(parts[3], false),
            Easy = Conversions.BooleanFromString(parts[4], true),
            Normal = Conversions.BooleanFromString(parts[5], true),
            Hard = Conversions.BooleanFromString(parts[6], true),
            Transferable = Conversions.BooleanFromString(parts[7], false),
        };
    }

    public void Serialize(MemoryStream memoryStream)
    {
        StreamHelpers.WriteUnicodeString(memoryStream, HouseType != null ? HouseType.ININame : Constants.NoneValue1);
        StreamHelpers.WriteUnicodeString(memoryStream, Name);

        StreamHelpers.WriteBool(memoryStream, Disabled);
        StreamHelpers.WriteBool(memoryStream, Easy);
        StreamHelpers.WriteBool(memoryStream, Normal);
        StreamHelpers.WriteBool(memoryStream, Hard);
        StreamHelpers.WriteBool(memoryStream, Transferable);

        StreamHelpers.WriteUnicodeString(memoryStream, EditorColor);

        StreamHelpers.WriteInt(memoryStream, Conditions.Count);
        foreach (var condition in Conditions)
        {
            condition.Serialize(memoryStream);
        }

        StreamHelpers.WriteInt(memoryStream, Actions.Count);
        foreach (var action in Actions)
        {
            action.Serialize(memoryStream);
        }
    }

    public void Deserialize(MemoryStream memoryStream)
    {
        LoadedHouseTypeName = StreamHelpers.ReadUnicodeString(memoryStream);
        Name = StreamHelpers.ReadUnicodeString(memoryStream);                        
        
        Disabled = StreamHelpers.ReadBool(memoryStream);
        Easy = StreamHelpers.ReadBool(memoryStream);
        Normal = StreamHelpers.ReadBool(memoryStream);
        Hard = StreamHelpers.ReadBool(memoryStream);
        Transferable = StreamHelpers.ReadBool(memoryStream);

        EditorColor = StreamHelpers.ReadUnicodeString(memoryStream);            
        
        int conditionCount = StreamHelpers.ReadInt(memoryStream);
        Conditions = new List<TriggerCondition>(conditionCount);
        for (int i = 0; i < conditionCount; i++)
        {
            var condition = new TriggerCondition();
            condition.Deserialize(memoryStream);
            Conditions.Add(condition);
        }

        int actionCount = StreamHelpers.ReadInt(memoryStream);
        Actions = new List<TriggerAction>(actionCount);
        for (int i = 0; i < actionCount; i++)
        {
            var action = new TriggerAction();
            action.Deserialize(memoryStream);
            Actions.Add(action);
        }
    }

    public static void CopyToClipboard(Trigger trigger, Tag tag, Map source = null)
    {
        if (trigger == null || tag == null)
            return;

        byte[] bytes;
        using var memoryStream = new MemoryStream();

        trigger.Serialize(memoryStream);
        tag.Serialize(memoryStream);

        // TI: append optional data after WAE's original clipboard record.
        if (source != null)
        {
            StreamHelpers.WriteInt(memoryStream, 0x544901);
            foreach (string value in new[] { trigger.ID, tag.ID, trigger.LinkedTrigger?.ID,
                source.TIMetadata.GetFolder(trigger), source.TIMetadata.GetNote(trigger) })
                StreamHelpers.WriteUnicodeString(memoryStream, value ?? "");
        }

        bytes = memoryStream.ToArray();
        Clipboard.SetData(Constants.ClipboardTriggerFormatValue, bytes);
    }

    public static (Trigger, Tag) GetTriggerAndTagFromClipboard(Map map)
    {
        if (!HasTriggerInClipboard())
            return (null, null);

        var bytes = (byte[])Clipboard.GetData(Constants.ClipboardTriggerFormatValue);
        using var memoryStream = new MemoryStream(bytes);

        var trigger = new Trigger(map.GetNewUniqueInternalId());
        trigger.Deserialize(memoryStream);
        trigger.HouseType = map.FindHouseType(trigger.LoadedHouseTypeName);

        var tag = new Tag();
        tag.ID = map.GetNewUniqueInternalId(trigger.ID);
        tag.Deserialize(memoryStream);
        tag.Trigger = trigger;

        string original = null, originalTag = null, link = null, folder = null, note = null;
        if (memoryStream.Length - memoryStream.Position >= 4 && StreamHelpers.ReadInt(memoryStream) == 0x544901)
        {
            original = StreamHelpers.ReadUnicodeString(memoryStream);
            originalTag = StreamHelpers.ReadUnicodeString(memoryStream);
            link = StreamHelpers.ReadUnicodeString(memoryStream);
            folder = StreamHelpers.ReadUnicodeString(memoryStream);
            note = StreamHelpers.ReadUnicodeString(memoryStream);
        }
        if (!TI.TITriggerReferences.PreparePaste(map, trigger, tag, original, originalTag, link))
            return (null, null);
        map.TIMetadata.SetFolder(trigger, folder);
        map.TIMetadata.SetNote(trigger, note);
        return (trigger, tag);
    }

    public static bool HasTriggerInClipboard()
    {
        return Clipboard.ContainsData(Constants.ClipboardTriggerFormatValue);
    }
}
