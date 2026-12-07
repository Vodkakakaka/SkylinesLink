import { canonical } from './profile.mjs';

// Emit only models consumed by desktop code; no game or reflection dependency.
export function generateDeployment(entries, sharedTypes, historyLimitsCs) {
  const names=['core-manifest','activation-record','authorization-snapshot','authorization-snapshot-v2','operation-history-checkpoint','operation-history-checkpoint-v2','operation-history-checkpoint-v3','operation-history-checkpoint-v4','operation-history-checkpoint-v5','operation-history-checkpoint-v6','operation-history-checkpoint-v7','operation-history-checkpoint-v8','operation-history-checkpoint-v9','operation-history-checkpoint-v10','operation-history-checkpoint-v11','operation-history-checkpoint-v12','operation-history-checkpoint-v13','operation-history-checkpoint-v14','native-history-request','native-history-capture','native-history-request-v2','native-history-capture-v2','native-history-request-v3','native-history-capture-v3','native-operation-history-capture-v2','native-operation-history-capture-v3','native-operation-history-capture-v4','native-operation-history-capture-v5','native-operation-history-capture-v6','native-operation-history-capture-v7','native-operation-history-capture-v8','native-operation-history-capture-v9','native-operation-history-capture-v10','native-operation-history-capture-v11','native-operation-history-capture-v12','native-operation-history-capture-v13'];
  names.push('operation-history-checkpoint-v15','native-operation-history-capture-v14');
  names.push('operation-history-checkpoint-v16','native-operation-history-capture-v15');
  names.push('operation-history-checkpoint-v17','native-operation-history-capture-v16','operation-history-checkpoint-v18','native-operation-history-capture-v17');
  names.push('operation-history-checkpoint-v19','native-operation-history-capture-v18');
  names.push('operation-history-checkpoint-v20','native-operation-history-capture-v19');
  names.push('operation-history-checkpoint-v21','native-operation-history-capture-v20');
  names.push('operation-history-checkpoint-v22','native-operation-history-capture-v21');
  names.push('operation-history-checkpoint-v23','native-operation-history-capture-v22');
  names.push('operation-history-checkpoint-v24','native-operation-history-capture-v23');
  names.push('operation-history-checkpoint-v25','native-operation-history-capture-v24');
  names.push('operation-history-checkpoint-v26','native-operation-history-capture-v25');
  names.push('operation-history-checkpoint-v27','native-operation-history-capture-v26');
  const selected=entries.filter(e=>names.includes(e.name));
  if(selected.length!==names.length)throw new Error('桌面契约子集不完整');
  const pascal=s=>s[0].toUpperCase()+s.slice(1), title=s=>s.split('-').map(pascal).join('');
  const quote=s=>'@"'+s.replaceAll('"','""')+'"';
  const shape=s=>canonical(JSON.parse(JSON.stringify({...s,nullable:undefined},(k,v)=>['csName','deployName'].includes(k)?undefined:v)));
  const sharedNames=new Map(Object.entries(sharedTypes).map(([name,model])=>[shape(model),name]));
  const classes=[],methods=[],registered=new Set();
  function type(s) {
    const value=s.type==='object'||s.type==='union'?s.deployName:s.type==='array'?'List<'+type(s.items)+'>':s.type==='string'?'string':s.type==='integer'?'long':s.type==='number'?'double':s.type==='boolean'?'bool':null;
    if(!value)throw new Error('桌面子集不支持结构 '+s.type);
    return value+(s.nullable?'?':'');
  }
  function limits(s) { return s.minLength+', '+s.maxLength+', '+(s.const!==undefined?quote(s.const):'null')+', '+(s.enum?'new string[] { '+s.enum.map(quote).join(', ')+' }':'null'); }
  function check(s,v) {
    if(s.boundary||s.decimal)throw new Error('桌面子集出现未支持结构，先扩生成实现');
    if(s.nullable)return 'if('+v+'.ValueKind != JsonValueKind.Null) { '+check({...s,nullable:false},v)+' }';
    if(s.type==='object'||s.type==='union')return 'Validate'+s.deployName+'('+v+');';
    if(s.type==='array')return 'Array('+v+', '+s.minItems+', '+s.maxItems+'); foreach(var item in '+v+'.EnumerateArray()) { '+check(s.items,'item')+' }';
    if(s.type==='string')return 'String('+v+', '+limits(s)+');';
    if(s.type==='integer'||s.type==='number')return 'Number('+v+', '+s.minimum+'d, '+s.maximum+'d, '+(s.type==='integer')+');';
    if(s.type==='boolean')return 'if('+v+'.ValueKind != JsonValueKind.True && '+v+'.ValueKind != JsonValueKind.False) throw Invalid();';
    throw new Error('桌面子集不支持结构 '+s.type);
  }
  function read(s,v) {
    if(s.nullable)return '('+v+'.ValueKind == JsonValueKind.Null ? ('+type(s)+')null : '+read({...s,nullable:false},v)+')';
    return s.type==='object'||s.type==='union'?'Read'+s.deployName+'('+v+')':s.type==='array'?v+'.EnumerateArray().Select(item => '+read(s.items,'item')+').ToList()':s.type==='string'?v+'.GetString()!':s.type==='integer'?'checked((long)'+v+'.GetDouble())':s.type==='number'?v+'.GetDouble()':v+'.GetBoolean()';
  }
  function checkValue(s,v) {
    if(s.nullable)return 'if('+v+' != null) { '+checkValue({...s,nullable:false},['integer','number','boolean'].includes(s.type)?v+'.Value':v)+' }';
    if(s.type==='object'||s.type==='union')return 'CheckValue'+s.deployName+'('+v+');';
    if(s.type==='array')return 'if('+v+' == null || '+v+'.Count < '+s.minItems+' || '+v+'.Count > '+s.maxItems+') throw Invalid(); foreach(var item in '+v+') { '+checkValue(s.items,'item')+' }';
    if(s.type==='string')return 'StringValue('+v+', '+limits(s)+');';
    if(s.type==='integer'||s.type==='number')return 'NumberValue('+v+', '+s.minimum+'d, '+s.maximum+'d, '+(s.type==='integer')+');';
    if(s.type==='boolean')return '';
    throw new Error('桌面值校验不支持结构 '+s.type);
  }
  function write(s,v) {
    if(s.nullable)return 'if('+v+' == null) w.WriteNullValue(); else { '+write({...s,nullable:false},['integer','number','boolean'].includes(s.type)?v+'.Value':v)+' }';
    if(s.type==='object'||s.type==='union')return 'Write'+s.deployName+'(w, '+v+');';
    if(s.type==='array')return 'w.WriteStartArray(); foreach(var item in '+v+') { '+write(s.items,'item')+' } w.WriteEndArray();';
    return 'w.'+(s.type==='string'?'WriteStringValue':s.type==='boolean'?'WriteBooleanValue':'WriteNumberValue')+'('+v+');';
  }
  function register(s,initialName) {
    const name=sharedNames.get(shape(s))??initialName;
    if(s.type==='object'||s.type==='union') {
      s.deployName=name;
      if(registered.has(name))return;
      registered.add(name);
    }
    if(s.type==='object') {
      const properties=Object.entries(s.properties);
      const optional=properties.filter(([k])=>!s.required.includes(k));
      if(optional.some(([,v])=>v.nullable))throw new Error('桌面子集可空的可选字段需要独立的 presence 表示');
      for(const [k,v] of properties)register(v,name+pascal(k));
      const isOptional=k=>!s.required.includes(k);
      const valueModel=(k,v)=>isOptional(k)?{...v,nullable:true}:v;
      const property='v.';
      const extraKeys=optional.length?', new string[] { '+optional.map(([k])=>quote(k)).join(', ')+' }':'';
      classes.push('public sealed class '+name+' { '+properties.map(([k,v])=>'public '+type(valueModel(k,v))+' '+pascal(k)+' { get; set; } = default!;').join(' ')+' }');
      methods.push('private static void Validate'+name+'(JsonElement t) { Object(t, new string[] { '+properties.filter(([k])=>!isOptional(k)).map(([k])=>quote(k)).join(', ')+' }, '+s.maxProperties+extraKeys+'); '+properties.map(([k,v],i)=>isOptional(k)
        ? 'if(t.TryGetProperty('+quote(k)+', out var p'+i+')) { '+check(v,'p'+i)+' }'
        : 'var p'+i+'=t.GetProperty('+quote(k)+'); '+check(v,'p'+i)).join(' ')+' }');
      methods.push('private static '+name+' Read'+name+'(JsonElement t) => new '+name+' { '+properties.map(([k,v],i)=>pascal(k)+' = '+(isOptional(k)
        ? '(t.TryGetProperty('+quote(k)+', out var p'+i+') ? '+read(v,'p'+i)+' : ('+type(valueModel(k,v))+')null)'
        : read(v,'t.GetProperty('+quote(k)+')'))).join(', ')+' };');
      methods.push('private static void CheckValue'+name+'('+name+' v) { if(v == null) throw Invalid(); '+properties.map(([k,v])=>checkValue(valueModel(k,v),property+pascal(k))).join(' ')+' }');
      methods.push('private static void Write'+name+'(Utf8JsonWriter w, '+name+' v) { w.WriteStartObject(); '+properties.map(([k,v])=>{
        const member=property+pascal(k);
        const value=isOptional(k)&&['integer','number','boolean'].includes(v.type)?member+'.Value':member;
        const body='w.WritePropertyName('+quote(k)+'); '+write(v,value);
        return isOptional(k)?'if('+member+' != null) { '+body+' }':body;
      }).join(' ')+' w.WriteEndObject(); }');
    } else if(s.type==='array')register(s.items,name+'Item');
    else if(s.type==='union') {
      classes.push('public abstract class '+name+' { internal '+name+'() {} }');
      for(const branch of s.branches) {
        register(branch,name+pascal(branch.properties.kind.const));
        const position=classes.findIndex(c=>c.startsWith('public sealed class '+branch.deployName+' {'));
        classes[position]=classes[position].replace('class '+branch.deployName+' {','class '+branch.deployName+' : '+name+' {');
      }
      methods.push('private static void Validate'+name+'(JsonElement t) { if(t.ValueKind != JsonValueKind.Object || !t.TryGetProperty("kind",out var kind) || kind.ValueKind != JsonValueKind.String) throw Invalid(); switch(kind.GetString()) { '+s.branches.map(b=>'case '+quote(b.properties.kind.const)+': Validate'+b.deployName+'(t); return;').join(' ')+' default: throw Invalid(); } }');
      methods.push('private static '+name+' Read'+name+'(JsonElement t) { switch(t.GetProperty("kind").GetString()) { '+s.branches.map(b=>'case '+quote(b.properties.kind.const)+': return Read'+b.deployName+'(t);').join(' ')+' default: throw Invalid(); } }');
      for(const [action,body] of [['CheckValue',b=>'CheckValue'+b.deployName+'(item);'],['Write',b=>'Write'+b.deployName+'(w,item);']])
        methods.push('private static void '+action+name+'('+(action==='Write'?'Utf8JsonWriter w, ':'')+name+' v) { switch(v) { '+s.branches.map(b=>'case '+b.deployName+' item: '+body(b)+' return;').join(' ')+' default: throw Invalid(); } }');
    }
  }
  selected.forEach(e=>register(e.model,title(e.name)));
  // Validate the whole document without materializing its records list.
  const checkpoint=selected.find(e=>e.name==='operation-history-checkpoint');
  const publicMethods=selected.filter(e=>!e.name.startsWith('operation-history-checkpoint')).map(e=>'public static '+title(e.name)+' Parse'+title(e.name)+'(string json) { using var doc=ParseDocument(json); Validate'+title(e.name)+'(doc.RootElement); return Read'+title(e.name)+'(doc.RootElement); }');
  publicMethods.push('public static JsonDocument ParseHistoryCheckpoint(string json) { var doc=ParseDocument(json); try { ValidateOperationHistoryCheckpoint(doc.RootElement); return doc; } catch { doc.Dispose(); throw; } }');
  const rootValidate=methods.findIndex(s=>s.startsWith('private static void ValidateOperationHistoryCheckpoint('));
  methods[rootValidate]=methods[rootValidate].replace('private static','public static');
  for(const revision of selected.map(e=>e.name.match(/^operation-history-checkpoint-v(\d+)$/)?.[1]).filter(Boolean))
    publicMethods.push('public static JsonDocument ParseHistoryCheckpointV'+revision+'(string json) => ParseMixedHistoryCheckpoint(json, ValidateOperationHistoryCheckpointV'+revision+');');
  publicMethods.push('private static JsonDocument ParseMixedHistoryCheckpoint(string json, Action<JsonElement> validate) { StrictJsonSyntax.ValidateMixedHistoryCheckpoint(json); var doc=JsonDocument.Parse(json,new JsonDocumentOptions { MaxDepth=33, AllowTrailingCommas=false, CommentHandling=JsonCommentHandling.Disallow }); try { validate(doc.RootElement); return doc; } catch { doc.Dispose(); throw; } }');
  const rootValidate2=methods.findIndex(s=>s.startsWith('private static void ValidateOperationHistoryCheckpointV2('));
  methods[rootValidate2]=methods[rootValidate2].replace('private static','public static');
  publicMethods.push('public static HistorySourceV2 DecodeHistorySourceV2(JsonElement value) { ValidateHistorySourceV2(value); return ReadHistorySourceV2(value); }');
  publicMethods.push('public static SaveHistoryRecord DecodeSaveHistoryRecord(JsonElement value) { ValidateSaveHistoryRecord(value); return ReadSaveHistoryRecord(value); }');
  publicMethods.push('public static AutosaveHistoryRecord DecodeAutosaveHistoryRecord(JsonElement value) { ValidateAutosaveHistoryRecord(value); return ReadAutosaveHistoryRecord(value); }');
  publicMethods.push('public static SimulationSpeedRecord DecodeSimulationSpeedRecord(JsonElement value) { ValidateSimulationSpeedRecord(value); return ReadSimulationSpeedRecord(value); }');
  publicMethods.push('public static SimulationAdvanceRecord DecodeSimulationAdvanceRecord(JsonElement value) { ValidateSimulationAdvanceRecord(value); return ReadSimulationAdvanceRecord(value); }');
  publicMethods.push('public static MilestoneCloseRecord DecodeMilestoneCloseRecord(JsonElement value) { ValidateMilestoneCloseRecord(value); return ReadMilestoneCloseRecord(value); }');
  publicMethods.push('public static DevelopmentUnlockRecord DecodeDevelopmentUnlockRecord(JsonElement value) { ValidateDevelopmentUnlockRecord(value); return ReadDevelopmentUnlockRecord(value); }');
  publicMethods.push('public static LandPurchaseRecord DecodeLandPurchaseRecord(JsonElement value) { ValidateLandPurchaseRecord(value); return ReadLandPurchaseRecord(value); }');
  publicMethods.push('public static GameExitRecord DecodeGameExitRecord(JsonElement value) { ValidateGameExitRecord(value); return ReadGameExitRecord(value); }');
  publicMethods.push('public static ObjectNameChangeRecord DecodeObjectNameChangeRecord(JsonElement value) { ValidateObjectNameChangeRecord(value); return ReadObjectNameChangeRecord(value); }');
  publicMethods.push('public static ZonePaintRecord DecodeZonePaintRecord(JsonElement value) { ValidateZonePaintRecord(value); return ReadZonePaintRecord(value); }');
  publicMethods.push('public static RoadBuildRecord DecodeRoadBuildRecord(JsonElement value) { ValidateRoadBuildRecord(value); return ReadRoadBuildRecord(value); }');
  publicMethods.push('public static RoadBuildRecordV2 DecodeRoadBuildRecordV2(JsonElement value) { ValidateRoadBuildRecordV2(value); return ReadRoadBuildRecordV2(value); }');
  publicMethods.push('public static BuildingBuildRecord DecodeBuildingBuildRecord(JsonElement value) { ValidateBuildingBuildRecord(value); return ReadBuildingBuildRecord(value); }');
  publicMethods.push('public static FixedUpgradeRecord DecodeFixedUpgradeRecord(JsonElement value) { ValidateFixedUpgradeRecord(value); return ReadFixedUpgradeRecord(value); }');
  publicMethods.push('public static FixedUpgradeRecordV2 DecodeFixedUpgradeRecordV2(JsonElement value) { ValidateFixedUpgradeRecordV2(value); return ReadFixedUpgradeRecordV2(value); }');
  publicMethods.push('public static RoadZoningRecord DecodeRoadZoningRecord(JsonElement value) { ValidateRoadZoningRecord(value); return ReadRoadZoningRecord(value); }');
  publicMethods.push('public static RoadZoningRecordV2 DecodeRoadZoningRecordV2(JsonElement value) { ValidateRoadZoningRecordV2(value); return ReadRoadZoningRecordV2(value); }');
  publicMethods.push('public static BuildingServicePolicyRecord DecodeBuildingServicePolicyRecord(JsonElement value) { ValidateBuildingServicePolicyRecord(value); return ReadBuildingServicePolicyRecord(value); }');
  publicMethods.push('public static BuildingServiceDistrictRecord DecodeBuildingServiceDistrictRecord(JsonElement value) { ValidateBuildingServiceDistrictRecord(value); return ReadBuildingServiceDistrictRecord(value); }');
  publicMethods.push('public static TransportLineFareRecord DecodeTransportLineFareRecord(JsonElement value) { ValidateTransportLineFareRecord(value); return ReadTransportLineFareRecord(value); }');
  publicMethods.push('public static TransportVehicleSelectionRecord DecodeTransportVehicleSelectionRecord(JsonElement value) { ValidateTransportVehicleSelectionRecord(value); return ReadTransportVehicleSelectionRecord(value); }');
  publicMethods.push('public static TransportLineVehicleCountRecord DecodeTransportLineVehicleCountRecord(JsonElement value) { ValidateTransportLineVehicleCountRecord(value); return ReadTransportLineVehicleCountRecord(value); }');
  publicMethods.push('public static TransportLineServiceRecord DecodeTransportLineServiceRecord(JsonElement value) { ValidateTransportLineServiceRecord(value); return ReadTransportLineServiceRecord(value); }');
  publicMethods.push('public static TaskDecision DecodeTaskDecision(JsonElement value) { ValidateTaskDecision(value); return ReadTaskDecision(value); }');
  for(const part of ['Source','Record']) publicMethods.push('public static History'+part+' DecodeHistory'+part+'(JsonElement value) { ValidateHistory'+part+'(value); return ReadHistory'+part+'(value); }');
  const writable = selected.filter(e=>e.name==='activation-record'||e.name==='authorization-snapshot-v2'||e.name.startsWith('native-')&&e.name.includes('-capture'));
  for (const name of writable.map(e=>title(e.name))) {
    publicMethods.push('public static void Write'+name+'(Utf8JsonWriter writer, '+name+' value) { CheckValue'+name+'(value); Write'+name+'Core(writer,value); }');
    for (let i=0;i<methods.length;i++) methods[i]=methods[i].replaceAll('Write'+name+'(', 'Write'+name+'Core(');
  }
  return ['// <auto-generated/>','#nullable enable','using System;','using System.Collections.Generic;','using System.Linq;','using System.Text.Json;',
    'namespace SkylinesLink.Deployment.Generated {',historyLimitsCs,...classes,'public static class DeploymentContract {',
    'private static FormatException Invalid() => new FormatException("桌面契约校验失败");',
    'private static JsonDocument ParseDocument(string json) { StrictJsonSyntax.Validate(json); return JsonDocument.Parse(json,new JsonDocumentOptions { MaxDepth=33, AllowTrailingCommas=false, CommentHandling=JsonCommentHandling.Disallow }); }',
    'private static void Object(JsonElement t, string[] keys, int maximum, string[]? optional = null) { if(t.ValueKind != JsonValueKind.Object) throw Invalid(); var actual=new HashSet<string>(StringComparer.Ordinal); foreach(var p in t.EnumerateObject()) { if(!keys.Contains(p.Name,StringComparer.Ordinal) && optional?.Contains(p.Name,StringComparer.Ordinal) != true) throw Invalid(); actual.Add(p.Name); } if(actual.Count>maximum || keys.Any(k=>!actual.Contains(k))) throw Invalid(); }',
    'private static void Array(JsonElement t,int minimum,int maximum) { if(t.ValueKind != JsonValueKind.Array || t.GetArrayLength()<minimum || t.GetArrayLength()>maximum) throw Invalid(); }',
    'private static void String(JsonElement t,int minimum,int maximum,string? constant,string[]? choices) { if(t.ValueKind != JsonValueKind.String) throw Invalid(); StringValue(t.GetString(),minimum,maximum,constant,choices); }',
    'private static void StringValue(string? value,int minimum,int maximum,string? constant,string[]? choices) { if(value==null) throw Invalid(); var length=0; for(var i=0;i<value.Length;i++,length++) { if(char.IsHighSurrogate(value[i])) { if(++i>=value.Length || !char.IsLowSurrogate(value[i])) throw Invalid(); } else if(char.IsLowSurrogate(value[i])) throw Invalid(); } if(length<minimum || length>maximum || constant!=null && value!=constant || choices!=null && !choices.Contains(value,StringComparer.Ordinal)) throw Invalid(); }',
    'private static void Number(JsonElement t,double minimum,double maximum,bool integer) { if(t.ValueKind != JsonValueKind.Number || !t.TryGetDouble(out var n)) throw Invalid(); NumberValue(n,minimum,maximum,integer); }',
    'private static void NumberValue(double n,double minimum,double maximum,bool integer) { if(!double.IsFinite(n) || n<minimum || n>maximum || integer && (Math.Truncate(n)!=n || Math.Abs(n)>9007199254740991d)) throw Invalid(); }',
    ...methods,...publicMethods,'}','}',''].join('\n');
}
