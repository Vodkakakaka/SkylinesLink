import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { canonical, compileSchema, modelTypeShape as modelShape } from './profile.mjs';
import { deriveContractIdentities, reconcileContractIdentities } from './identity.mjs';
import { generateDeployment } from './deployment.mjs';
import { requireControlTransportProfile } from './control-profile.mjs';
import { readContractSchemas } from './schemas.mjs';
const root=path.resolve(path.dirname(fileURLToPath(import.meta.url)),'../..');
const check=process.argv.includes('--check');
const productVersion=JSON.parse(fs.readFileSync(path.join(root,'package.json'),'utf8')).version;
if(typeof productVersion!=='string' || productVersion.length>64 || !/^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$/.test(productVersion))
  throw new Error('package.json version 必须使用受支持的 major.minor.patch[-prerelease] 发行格式');
if(productVersion.split('-')[0].split('.').some(component=>Number(component)>65534))
  throw new Error('package.json version 的数字分量必须在 0—65534 内，以匹配受支持的 managed 构建版本');
const config=JSON.parse(fs.readFileSync(path.join(root,'contracts/capabilities.json'),'utf8'));
const controlTransportProfile=requireControlTransportProfile(
  JSON.parse(fs.readFileSync(path.join(root,'contracts/control-transport-profile.json'),'utf8')),config.capabilities);
const documents=readContractSchemas(path.join(root,'contracts/schemas'));
const currentIdentities=deriveContractIdentities(documents,config);
const entries=documents.map(({name,schema})=>({name,schema,model:compileSchema(schema,currentIdentities.metadataByName.get(name))}));
// The finite profile deliberately permits local refs only. These self-contained
// documents share wire values; reject drift before generating either consumer.
const schemaNamed=name=>documents.find(e=>e.name===name)?.schema;
const historyNames=new Set(['operation-query-v3','operation-lookup-v3','operation-lookup-v4','operation-lookup-v5','operation-lookup-v6','operation-history-checkpoint','operation-history-checkpoint-v2','operation-history-checkpoint-v3','native-history-request','native-history-capture','native-history-request-v2','native-history-capture-v2','native-history-request-v3','native-history-capture-v3','native-operation-history-capture','native-operation-history-capture-v2']);
historyNames.add('native-operation-capture');
const checkpointSchema=schemaNamed('operation-history-checkpoint');
if (!checkpointSchema || [...historyNames].some(name=>!schemaNamed(name))) throw new Error('历史契约子集不完整');
const sameShape=(a,b,label)=>{if(canonical(a)!==canonical(b))throw new Error('共享契约形状漂移：'+label);};
sameShape(schemaNamed('local-save-fingerprint-result').$defs.Fingerprint,
  schemaNamed('save-reopen-query-v4').$defs.Fingerprint,'LocalSave/Fingerprint');
sameShape(schemaNamed('save-overwrite-query').$defs.Fingerprint,
  schemaNamed('save-reopen-query-v4').$defs.Fingerprint,'LocalSave/OverwriteFingerprint');
const listedCloudVersion=schemaNamed('save-list-result').$defs.Entry.properties.cloudCandidateVersion;
const expectedCloudVersion=schemaNamed('save-reopen-query-v4').properties.cloudCandidateVersion;
sameShape(listedCloudVersion, {...expectedCloudVersion, type:['string','null'], description:listedCloudVersion.description}, 'CloudSave/Version');
const saveListV4=schemaNamed('save-list-result-v4').$defs;
const reopenV5=schemaNamed('save-reopen-query-v5');
const referenceVersion=saveListV4.Entry.properties.referenceCandidateVersion;
sameShape(referenceVersion, {...reopenV5.properties.referenceCandidateVersion, type:['string','null'], description:referenceVersion.description}, 'ReferenceSave/Version');
sameShape(reopenV5.$defs.Fingerprint, schemaNamed('save-reopen-query-v4').$defs.Fingerprint, 'LocalSave/ReopenFingerprint');
sameShape(schemaNamed('local-save-fingerprint-result').$defs.Scope,
  schemaNamed('save-list-result').$defs.Scope,'SaveList/Scope');
sameShape(schemaNamed('save-list-query').$defs.Cursor,
  schemaNamed('save-list-result').$defs.Cursor,'SaveList/Cursor');
for (const key of ['Scope','Cursor']) sameShape(saveListV4[key],schemaNamed('save-list-result').$defs[key],'SaveListV4/'+key);
sameShape(schemaNamed('new-game-map-list-query').$defs.Cursor,
  schemaNamed('new-game-map-list-result').$defs.Cursor,'NewGameMapList/Cursor');
sameShape(schemaNamed('new-game-query').$defs.Configuration,
  schemaNamed('operation-journal-record-v18').$defs.NewGameTarget.properties.newGame,'NewGame/Configuration');
sameShape(schemaNamed('new-game-query').$defs.Identity,
  schemaNamed('operation-journal-record-v18').$defs.Identity,'NewGame/Identity');
const checkpoint2Schema=schemaNamed('operation-history-checkpoint-v2');
if(!checkpoint2Schema)throw new Error('完整Task历史契约缺失');
const checkpoint3Schema=schemaNamed('operation-history-checkpoint-v3');
const {type,properties,required,additionalProperties}=checkpoint2Schema;
sameShape(checkpoint3Schema.$defs.BaseCheckpoint,{type,properties,required,additionalProperties},'MixedSaveHistory/base');
for(const [key,value] of Object.entries(checkpoint2Schema.$defs))
  sameShape(checkpoint3Schema.$defs[key],value,'MixedSaveHistory/'+key);
const saveJournalSchema=schemaNamed('operation-journal-record-v4');
for (const key of ['SaveTarget','PreviousVersion'])
  sameShape(schemaNamed('operation-journal-record-v8').$defs[key],
    schemaNamed('operation-journal-record-v7').$defs[key],'OverwriteCommit/'+key);
for (const key of ['Identity','PositiveSafeInteger','Sha256','ContextSource'])
  sameShape(schemaNamed('operation-journal-record-v10').$defs[key],
    schemaNamed('operation-journal-record-v5').$defs[key],'SimulationSpeedCommit/'+key);
for(const key of ['AssetId','Sha256','SaveTarget','SaveArtifact'])
  sameShape(checkpoint3Schema.$defs[key],saveJournalSchema.$defs[key],'SaveHistory/'+key);
const saveTerminalSchema=saveJournalSchema.properties.entry.oneOf.find(value=>value.properties.kind.const==='saveTerminal');
const saveReceiptSchema=structuredClone(saveTerminalSchema);
delete saveReceiptSchema.properties.kind;
delete saveReceiptSchema.properties.operationId;
saveReceiptSchema.required=saveReceiptSchema.required.filter(key=>Object.hasOwn(saveReceiptSchema.properties,key));
sameShape(checkpoint3Schema.$defs.SaveHistoryReceipt,saveReceiptSchema,'SaveHistory/receipt');
const checkpoint4Schema=schemaNamed('operation-history-checkpoint-v4');
const autosaveJournal=schemaNamed('operation-journal-record-v5');
const nativeOperationCapture3=schemaNamed('native-operation-history-capture-v3');
historyNames.add('operation-history-checkpoint-v4');
historyNames.add('native-operation-history-capture-v3');
historyNames.add('operation-lookup-v7');
historyNames.add('operation-history-checkpoint-v5');
historyNames.add('native-operation-history-capture-v4');
historyNames.add('operation-lookup-v8');
historyNames.add('operation-history-checkpoint-v6');
historyNames.add('operation-history-checkpoint-v7');
historyNames.add('operation-history-checkpoint-v8');
historyNames.add('operation-history-checkpoint-v9');
historyNames.add('operation-history-checkpoint-v10');
historyNames.add('operation-history-checkpoint-v11');
historyNames.add('native-operation-history-capture-v5');
historyNames.add('operation-lookup-v9');
historyNames.add('native-operation-history-capture-v6');
historyNames.add('operation-lookup-v10');
historyNames.add('native-operation-history-capture-v7');
historyNames.add('operation-lookup-v11');
historyNames.add('native-operation-history-capture-v8');
historyNames.add('native-operation-history-capture-v9');
historyNames.add('operation-lookup-v12');
historyNames.add('operation-lookup-v13');
historyNames.add('operation-lookup-v14');
historyNames.add('operation-lookup-v15');
historyNames.add('operation-lookup-v16');
historyNames.add('operation-history-checkpoint-v12');
historyNames.add('native-operation-history-capture-v10');
historyNames.add('operation-lookup-v17');
historyNames.add('native-operation-history-capture-v11');
historyNames.add('operation-history-checkpoint-v13');
historyNames.add('operation-lookup-v18');
historyNames.add('native-operation-history-capture-v12');
historyNames.add('operation-history-checkpoint-v14');
historyNames.add('native-operation-history-capture-v13');
historyNames.add('operation-lookup-v19');
historyNames.add('operation-history-checkpoint-v15');
historyNames.add('native-operation-history-capture-v14');
historyNames.add('operation-lookup-v20');
historyNames.add('operation-history-checkpoint-v16');
historyNames.add('native-operation-history-capture-v15');
historyNames.add('operation-lookup-v21');
historyNames.add('operation-history-checkpoint-v17');
historyNames.add('native-operation-history-capture-v16');
historyNames.add('operation-lookup-v22');
historyNames.add('operation-history-checkpoint-v18');
historyNames.add('native-operation-history-capture-v17');
historyNames.add('fixed-upgrade-install-query');
historyNames.add('operation-lookup-v23');
historyNames.add('fixed-upgrade-install-command');
historyNames.add('operation-history-checkpoint-v19');
historyNames.add('operation-history-checkpoint-v20');
historyNames.add('native-operation-history-capture-v18');
historyNames.add('native-operation-history-capture-v19');
historyNames.add('operation-lookup-v24');
historyNames.add('operation-lookup-v25');
historyNames.add('road-zoning-preflight-query');
historyNames.add('road-zoning-commit-query');
historyNames.add('road-zoning-commit-query-v2');
historyNames.add('operation-history-checkpoint-v21');
historyNames.add('native-operation-history-capture-v20');
historyNames.add('operation-lookup-v26');
historyNames.add('operation-history-checkpoint-v22');
historyNames.add('native-operation-history-capture-v21');
historyNames.add('operation-lookup-v27');
historyNames.add('operation-history-checkpoint-v23');
historyNames.add('native-operation-history-capture-v22');
historyNames.add('operation-lookup-v28');
historyNames.add('operation-history-checkpoint-v24');
historyNames.add('native-operation-history-capture-v23');
historyNames.add('operation-lookup-v29');
for (const name of ['operation-history-checkpoint-v25','native-operation-history-capture-v24',
  'operation-lookup-v30','transport-line-vehicle-selection-set-query',
  'operation-history-checkpoint-v26','native-operation-history-capture-v25',
  'operation-lookup-v31','transport-line-service-set-query', 'operation-journal-record-v34',
  'operation-history-checkpoint-v27', 'native-operation-history-capture-v26',
  'operation-lookup-v32', 'transport-line-vehicle-count-set-query']) historyNames.add(name);
historyNames.add('fixed-upgrade-install-command-v2');
historyNames.add('fixed-upgrade-install-query-v2');
const nameJournal=schemaNamed('operation-journal-record-v20');
const nameCheckpoint=schemaNamed('operation-history-checkpoint-v13');
for (const consumer of ['operation-lookup-v18','native-operation-history-capture-v12'])
  for (const type of ['ObjectNameChangeRecord','ObjectNameChangeRecordTarget','ObjectNameChangeRecordReceipt','ObjectNameReadback'])
    sameShape(schemaNamed(consumer).$defs[type],nameCheckpoint.$defs[type],consumer+'/'+type);
sameShape(nameCheckpoint.$defs.ObjectNameChangeRecordTarget,nameJournal.$defs.ObjectNameChangeTarget,'ObjectNameChange/target');
sameShape(nameCheckpoint.$defs.ObjectNameReadback,nameJournal.$defs.ObjectNameReadback,'ObjectNameChange/readback');
sameShape(schemaNamed('object-name-change-query').properties.name,nameJournal.$defs.ObjectNameChangeTarget.properties.name,'ObjectNameChange/name');
const lookupWithLoadReason=structuredClone(schemaNamed('operation-lookup-v13'));
const loadLookup=lookupWithLoadReason.$defs.LiveLookup.oneOf.find(branch=>branch.properties.kind.const==='found');
const loadTerminal=schemaNamed('operation-journal-record').properties.entry.oneOf.find(branch=>branch.properties.kind.const==='terminal');
sameShape(loadLookup.properties.reasonCode,loadTerminal.properties.reasonCode,'LoadLookup/reason');
delete loadLookup.properties.reasonCode;
lookupWithLoadReason.$id=schemaNamed('operation-lookup-v12').$id;
sameShape(lookupWithLoadReason,schemaNamed('operation-lookup-v12'),'LoadLookup/base');
const historyLookupWithReason=structuredClone(schemaNamed('operation-lookup-v14'));
const publishedLoad=historyLookupWithReason.properties.result.oneOf.find(branch=>branch.properties.kind.const==='history')
  .properties.lookup.oneOf.find(branch=>branch.properties.kind.const==='found');
sameShape(publishedLoad.properties.reasonCode,loadTerminal.properties.reasonCode,'PublishedLoadLookup/reason');
delete publishedLoad.properties.reasonCode;
historyLookupWithReason.$id=schemaNamed('operation-lookup-v13').$id;
sameShape(historyLookupWithReason,schemaNamed('operation-lookup-v13'),'PublishedLoadLookup/base');
const lookupWithExit=structuredClone(schemaNamed('operation-lookup-v15'));
const exitJournal=schemaNamed('operation-journal-record-v19');
const exitTerminal=exitJournal.properties.entry.oneOf.find(branch=>branch.properties.kind.const==='gameExitTerminal');
sameShape(lookupWithExit.$defs.GameExitLookupTarget,exitJournal.$defs.GameExitTarget,'GameExitLookup/target');
sameShape(schemaNamed('game-exit-query').properties.saveOperationId,exitJournal.$defs.GameExitTarget.properties.saveOperationId,'GameExitQuery/save');
sameShape(lookupWithExit.$defs.SubmissionKnowledge,exitTerminal.properties.submissionKnowledge,'GameExitLookup/submissionKnowledge');
sameShape(lookupWithExit.$defs.GameExitLookupReceipt.properties.submissionKnowledge,{$ref:'#/$defs/SubmissionKnowledge'},'GameExitLookup/submissionReference');
sameShape(lookupWithExit.$defs.GameExitLookupReceipt.properties.reasonCode,exitTerminal.properties.reasonCode,'GameExitLookup/reasonCode');
delete lookupWithExit.$defs.GameExitLookupTarget;
delete lookupWithExit.$defs.GameExitLookupReceipt;
lookupWithExit.$defs.LiveLookup.oneOf=lookupWithExit.$defs.LiveLookup.oneOf.filter(branch=>branch.properties.kind.const!=='gameExitFound');
lookupWithExit.$id=schemaNamed('operation-lookup-v14').$id;
sameShape(compileSchema(lookupWithExit),compileSchema(schemaNamed('operation-lookup-v14')),'GameExitLookup/base');
const gameExitCheckpoint=schemaNamed('operation-history-checkpoint-v12');
const gameExitCapture=schemaNamed('native-operation-history-capture-v10');
const gameExitLookup=schemaNamed('operation-lookup-v16');
const newExitRecord=gameExitCheckpoint.$defs.GameExitRecord;
const exitCommit=exitJournal.properties.entry.oneOf.find(branch=>branch.properties.kind.const==='commitIntent');
sameShape(newExitRecord.properties.nativeHost.anyOf[0],exitCommit.properties.nativeHost,'GameExitHistory/nativeHost');
for (const schema of [gameExitCapture,gameExitLookup])
  sameShape(schema.$defs.GameExitRecord,newExitRecord,'GameExitHistory/record');
const publishedExitModel=compileSchema(gameExitCheckpoint).properties.gameExitRecords.items;
const {nullable: exitCaptureNullable, ...capturedExitModel}=compileSchema(gameExitCapture).properties.gameExitRecord;
sameShape(exitCaptureNullable,true,'GameExitHistory/captureNullable');
sameShape(capturedExitModel,publishedExitModel,'GameExitHistory/captureShape');
sameShape(gameExitCheckpoint.$defs.GameExitLookupReceipt.properties,
  {submissionKnowledge:exitTerminal.properties.submissionKnowledge,reasonCode:exitTerminal.properties.reasonCode},'GameExitHistory/receipt');
sameShape(gameExitCheckpoint.$defs.GameExitLookupTarget,exitJournal.$defs.GameExitTarget,'GameExitHistory/target');
const lookupWithoutExitHistory=structuredClone(gameExitLookup);
const publishedLookup=lookupWithoutExitHistory.properties.result.oneOf.find(branch=>branch.properties.kind.const==='history').properties.lookup;
publishedLookup.oneOf=publishedLookup.oneOf.filter(branch=>branch.properties.kind.const!=='gameExitFound');
sameShape(compileSchema(lookupWithoutExitHistory),compileSchema(schemaNamed('operation-lookup-v15')),'GameExitHistory/lookupBase');
const lookupWithObservation=structuredClone(schemaNamed('operation-lookup-v17'));
const observedExit=lookupWithObservation.properties.result.oneOf.find(branch=>branch.properties.kind.const==='history')
  .properties.lookup.oneOf.find(branch=>branch.properties.kind.const==='gameExitFound');
const captureWithObservation=structuredClone(schemaNamed('native-operation-history-capture-v11'));
sameShape(observedExit.properties.processObservation,captureWithObservation.properties.processObservation.anyOf[0],'GameExitObservation/shape');
delete observedExit.properties.processObservation;
lookupWithObservation.$id=gameExitLookup.$id;
sameShape(lookupWithObservation,gameExitLookup,'GameExitObservation/lookupBase');
delete captureWithObservation.properties.processObservation;
captureWithObservation.required=captureWithObservation.required.filter(property=>property!=='processObservation');
captureWithObservation.properties.formatVersion=gameExitCapture.properties.formatVersion;
captureWithObservation.$id=gameExitCapture.$id;
captureWithObservation.description=gameExitCapture.description;
sameShape(captureWithObservation,gameExitCapture,'GameExitObservation/captureBase');
const historyCaptureWithReason=structuredClone(schemaNamed('native-operation-history-capture-v9'));
const oldCapture=schemaNamed('native-operation-history-capture-v8');
sameShape(historyCaptureWithReason.properties.loadReasonCode,{...loadTerminal.properties.reasonCode,type:['string','null']},'NativeLoadLookup/reason');
sameShape(historyCaptureWithReason.properties.formatVersion,{type:'integer',minimum:12,maximum:12},'NativeLoadLookup/version');
delete historyCaptureWithReason.properties.loadReasonCode;
historyCaptureWithReason.required=historyCaptureWithReason.required.filter(property=>property!=='loadReasonCode');
historyCaptureWithReason.properties.formatVersion=oldCapture.properties.formatVersion;
historyCaptureWithReason.$id=oldCapture.$id;
historyCaptureWithReason.description=oldCapture.description;
sameShape(historyCaptureWithReason,oldCapture,'NativeLoadLookup/base');
for(const [key,value] of Object.entries(checkpoint3Schema.$defs))
  sameShape(checkpoint4Schema.$defs[key],value,'AutosaveHistory/'+key);
for(const key of ['AutosaveChange','AutosaveValues'])
  sameShape(checkpoint4Schema.$defs[key],autosaveJournal.$defs[key],'AutosaveHistory/journal/'+key);
const autosaveReceiptSchema=structuredClone(autosaveJournal.properties.entry.oneOf.find(value=>value.properties.kind.const==='autosaveTerminal'));
delete autosaveReceiptSchema.properties.kind;
delete autosaveReceiptSchema.properties.operationId;
autosaveReceiptSchema.required=autosaveReceiptSchema.required.filter(key=>Object.hasOwn(autosaveReceiptSchema.properties,key));
sameShape(checkpoint4Schema.$defs.AutosaveHistoryReceipt,autosaveReceiptSchema,'AutosaveHistory/receipt');
for(const key of ['AutosaveHistoryRecord','AutosaveHistoryReceipt','AutosaveChange','AutosaveValues'])
  sameShape(nativeOperationCapture3.$defs[key],checkpoint4Schema.$defs[key],'AutosaveHistory/native/'+key);
const checkpoint5Schema=schemaNamed('operation-history-checkpoint-v5');
for(const consumer of ['native-operation-history-capture-v4','operation-lookup-v8'])
  for(const key of ['Speed','SpeedTarget','SimulationSpeedReceipt','SimulationSpeedRecord'])
    sameShape(schemaNamed(consumer).$defs[key],checkpoint5Schema.$defs[key],'SimulationHistory/'+consumer+'/'+key);
const checkpoint6Schema=schemaNamed('operation-history-checkpoint-v6');
for(const consumer of ['native-operation-history-capture-v5','operation-lookup-v9'])
  for(const key of ['SimulationAdvanceRecord','SimulationAdvanceTarget','SimulationAdvanceEvidence','SimulationAdvanceReceipt','Frame'])
    sameShape(schemaNamed(consumer).$defs[key],checkpoint6Schema.$defs[key],'AdvanceHistory/'+consumer+'/'+key);
const advanceJournal=schemaNamed('operation-journal-record-v11');
sameShape(checkpoint6Schema.$defs.SimulationAdvanceTarget,advanceJournal.$defs.AdvanceTarget,'AdvanceJournal/target');
sameShape(checkpoint6Schema.$defs.SimulationAdvanceEvidence,advanceJournal.$defs.AdvanceEvidence,'AdvanceJournal/evidence');
const { submissionKey: advanceKey, ...advanceParameters }=schemaNamed('simulation-advance-query').properties;
sameShape(advanceParameters,advanceJournal.$defs.AdvanceTarget.properties,'AdvanceJournal/input');
const checkpoint7Schema=schemaNamed('operation-history-checkpoint-v7');
for(const [key,value] of Object.entries(checkpoint6Schema.$defs))
  sameShape(checkpoint7Schema.$defs[key],value,'MilestoneHistory/'+key);
const milestoneJournal=schemaNamed('operation-journal-record-v12');
sameShape(checkpoint7Schema.$defs.MilestoneTarget,milestoneJournal.$defs.MilestoneTarget,'MilestoneHistory/target');
const { close: milestoneCloseStatus, ...milestoneIdentity }=schemaNamed('milestone-state').$defs.PendingMilestone.properties;
sameShape(milestoneIdentity,milestoneJournal.$defs.MilestoneTarget.properties,'MilestoneHistory/pending identity');
const milestoneReceipt=structuredClone(milestoneJournal.properties.entry.oneOf.find(branch=>branch.properties.kind.const==='milestoneCloseTerminal'));
delete milestoneReceipt.properties.kind;
delete milestoneReceipt.properties.operationId;
milestoneReceipt.required=milestoneReceipt.required.filter(key=>Object.hasOwn(milestoneReceipt.properties,key));
sameShape(checkpoint7Schema.$defs.MilestoneCloseReceipt,milestoneReceipt,'MilestoneHistory/receipt');
for(const consumer of ['native-operation-history-capture-v6','operation-lookup-v10'])
  for(const key of ['MilestoneCloseRecord','MilestoneTarget','MilestoneCloseReceipt'])
    sameShape(schemaNamed(consumer).$defs[key],checkpoint7Schema.$defs[key],'MilestoneHistory/'+consumer+'/'+key);
const { submissionKey: milestoneKey, scope: milestoneScope, ...milestoneParameters }=schemaNamed('milestone-close-query').properties;
sameShape(milestoneScope,schemaNamed('milestone-state').oneOf[0].properties.scope,'MilestoneClose/scope');
sameShape(milestoneParameters,milestoneIdentity,'MilestoneClose/target');
const checkpoint8Schema=schemaNamed('operation-history-checkpoint-v8');
for(const [key,value] of Object.entries(checkpoint7Schema.$defs))
  sameShape(checkpoint8Schema.$defs[key],value,'DevelopmentHistory/'+key);
const developmentJournal=schemaNamed('operation-journal-record-v13');
for(const key of ['DevelopmentTarget','DevelopmentPointReadback'])
  sameShape(checkpoint8Schema.$defs[key],developmentJournal.$defs[key],'DevelopmentHistory/'+key);
const developmentReceipt=structuredClone(developmentJournal.properties.entry.oneOf.find(branch=>branch.properties.kind.const==='developmentUnlockTerminal'));
delete developmentReceipt.properties.kind;
delete developmentReceipt.properties.operationId;
developmentReceipt.required=developmentReceipt.required.filter(key=>Object.hasOwn(developmentReceipt.properties,key));
sameShape(checkpoint8Schema.$defs.DevelopmentUnlockReceipt,developmentReceipt,'DevelopmentHistory/receipt');
for(const consumer of ['native-operation-history-capture-v7','operation-lookup-v11'])
  for(const key of ['DevelopmentUnlockRecord','DevelopmentTarget','DevelopmentPointReadback','DevelopmentUnlockReceipt'])
    sameShape(schemaNamed(consumer).$defs[key],checkpoint8Schema.$defs[key],'DevelopmentHistory/'+consumer+'/'+key);
const { submissionKey: developmentKey, scope: developmentScope, ...developmentParameters }=schemaNamed('development-unlock-query').properties;
sameShape(developmentScope,milestoneScope,'DevelopmentUnlock/scope');
sameShape(developmentParameters,checkpoint8Schema.$defs.DevelopmentTarget.properties,'DevelopmentUnlock/target');
const checkpoint9Schema=schemaNamed('operation-history-checkpoint-v9');
const checkpoint10Schema=schemaNamed('operation-history-checkpoint-v10');
const checkpoint11Base=structuredClone(schemaNamed('operation-history-checkpoint-v11'));
sameShape(checkpoint11Base.properties.loadReasons.items.properties.reasonCode,loadTerminal.properties.reasonCode,'PublishedLoadHistory/reason');
delete checkpoint11Base.properties.loadReasons;
checkpoint11Base.required=checkpoint11Base.required.filter(property=>property!=='loadReasons');
checkpoint11Base.properties.taskResumeProofs.minItems=1;
checkpoint11Base.$id=checkpoint10Schema.$id;
checkpoint11Base.description=checkpoint10Schema.description;
sameShape(checkpoint11Base,checkpoint10Schema,'PublishedLoadHistory/base');
for(const [key,value] of Object.entries(checkpoint9Schema.$defs))
  sameShape(checkpoint10Schema.$defs[key],value,'ResumedTaskHistory/'+key);
for(const name of ['operation-journal-record-v17','operation-history-checkpoint-v10'])
  for(const key of ['TaskSaveSource','PreviousVersion'])
    sameShape(schemaNamed(name).$defs[key],schemaNamed('operation-journal-record-v16').$defs[key],name+'/'+key);
for(const [key,value] of Object.entries(checkpoint8Schema.$defs))
  sameShape(checkpoint9Schema.$defs[key],value,'LandPurchaseHistory/'+key);
const landPurchaseJournal=schemaNamed('operation-journal-record-v14');
for(const key of ['LandPurchaseTarget','LandPurchaseEvidence','Sha256'])
  sameShape(checkpoint9Schema.$defs[key],landPurchaseJournal.$defs[key],'LandPurchaseHistory/'+key);
const landPurchaseReceipt=structuredClone(landPurchaseJournal.properties.entry.oneOf.find(branch=>branch.properties.kind.const==='landPurchaseTerminal'));
delete landPurchaseReceipt.properties.kind;
delete landPurchaseReceipt.properties.operationId;
landPurchaseReceipt.required=landPurchaseReceipt.required.filter(key=>Object.hasOwn(landPurchaseReceipt.properties,key));
sameShape(checkpoint9Schema.$defs.LandPurchaseReceipt,landPurchaseReceipt,'LandPurchaseHistory/receipt');
for(const consumer of ['native-operation-history-capture-v8','operation-lookup-v12'])
  for(const key of ['LandPurchaseRecord','LandPurchaseTarget','LandPurchaseEvidence','LandPurchaseReceipt'])
    sameShape(schemaNamed(consumer).$defs[key],checkpoint9Schema.$defs[key],consumer+'/'+key);
const { submissionKey: landPurchaseKey, scope: landPurchaseScope, ...landPurchaseParameters }=schemaNamed('land-purchase-query').properties;
sameShape(landPurchaseScope,developmentScope,'LandPurchase/scope');
sameShape(landPurchaseParameters,landPurchaseJournal.$defs.LandPurchaseTarget.properties,'LandPurchase/target');
for(const consumer of ['land-state-v2','land-purchase-query'])
  sameShape(schemaNamed(consumer).$defs.Sha256,checkpoint9Schema.$defs.Sha256,consumer+'/fingerprint');
for(const name of ['land-query','land-state','land-state-v2'])
  sameShape(schemaNamed(name).$defs.Scope,developmentScope,name+'/scope');
const zoneLotsQuery=schemaNamed('zone-lots-query'), zoneLotsResult=schemaNamed('zone-lots-result');
sameShape(zoneLotsQuery.$defs.Scope,schemaNamed('zone-cells-query').$defs.Scope,'ZoneLots/query-scope');
sameShape(zoneLotsResult.$defs.Scope,zoneLotsQuery.$defs.Scope,'ZoneLots/result-scope');
sameShape(zoneLotsResult.$defs.Entity,zoneLotsQuery.$defs.Entity,'ZoneLots/block-identity');
sameShape(zoneLotsResult.oneOf[1],schemaNamed('zone-cells-result').oneOf[1],'ZoneLots/unavailable');
const zoneLotAssetsQuery=schemaNamed('zone-lot-assets-query'), zoneLotAssetsResult=schemaNamed('zone-lot-assets-result');
for(const name of ['Scope','Entity','Lot','Cursor'])
  sameShape(zoneLotAssetsQuery.$defs[name],zoneLotAssetsResult.$defs[name],'ZoneLotAssets/'+name);
for(const name of ['Scope','Entity'])
  sameShape(zoneLotAssetsQuery.$defs[name],zoneLotsResult.$defs[name],'ZoneLots/'+name);
for(const name of zoneLotAssetsQuery.$defs.Lot.required)
  sameShape(zoneLotAssetsQuery.$defs.Lot.properties[name],zoneLotsResult.$defs.Lot.properties[name],'ZoneLots/locator/'+name);
const zoneLotBuildingsQuery=schemaNamed('zone-lot-buildings-query'), zoneLotBuildingsResult=schemaNamed('zone-lot-buildings-result');
for(const name of ['Scope','Entity','Lot','Point'])
  sameShape(zoneLotBuildingsQuery.$defs[name],zoneLotBuildingsResult.$defs[name],'ZoneLotBuildings/'+name);
for(const name of ['Scope','Entity','Lot'])
  sameShape(zoneLotBuildingsQuery.$defs[name],zoneLotAssetsQuery.$defs[name],'ZoneLotBuildings/locator/'+name);
sameShape(zoneLotBuildingsQuery.$defs.Point,zoneLotsResult.$defs.Point,'ZoneLotBuildings/point');
sameShape(zoneLotBuildingsQuery.properties.corners,zoneLotsResult.$defs.Lot.properties.corners,'ZoneLotBuildings/query-corners');
sameShape(zoneLotBuildingsResult.oneOf[0].properties.corners,zoneLotBuildingsQuery.properties.corners,'ZoneLotBuildings/result-corners');
for(const name of ['city-demand-query','city-demand-result'])
  sameShape(schemaNamed(name).$defs.Scope,zoneLotsQuery.$defs.Scope,name+'/scope');
sameShape(schemaNamed('city-demand-result').oneOf[1],schemaNamed('zone-cells-result').oneOf[1],'CityDemand/unavailable');
for(const schema of ['building-infrastructure-query','building-infrastructure-result'])
  for(const definition of ['Scope','Entity'])
    sameShape(schemaNamed(schema).$defs[definition],schemaNamed('network-lane-query').$defs[definition],schema+'/'+definition);
const zonePaintIntent=entries.find(entry=>entry.name==='operation-journal-record-v21').model.properties.entry.branches
  .find(branch=>branch.properties.kind.const==='accepted').properties.target;
const zonePaintSelectionModel=entries.find(entry=>entry.name==='zone-paint-query').model;
const zonePaintCommitModel=entries.find(entry=>entry.name==='zone-paint-commit-query').model;
sameShape(zonePaintIntent.properties.selection,zonePaintSelectionModel,'ZonePaint/selection');
sameShape(zonePaintCommitModel.properties.selection,zonePaintSelectionModel,'ZonePaint/commit-selection');
sameShape(zonePaintCommitModel.properties.candidateVersion,zonePaintIntent.properties.candidateVersion,'ZonePaint/commit-version');
const roadBuildIntent=entries.find(entry=>entry.name==='operation-journal-record-v22').model.properties.entry.branches
  .find(branch=>branch.properties.kind.const==='accepted').properties.target;
const roadDefinitionQuery=entries.find(entry=>entry.name==='road-definition-query-v14');
const roadBuildQuery=entries.find(entry=>entry.name==='road-build-query');
const buildingBuildCommand=entries.find(entry=>entry.name==='building-build-command').model;
const buildingRelocationResult=entries.find(entry=>entry.name==='building-relocation-definition-v2');
const buildingDefinitionResult=entries.find(entry=>entry.name==='building-definition-result-v5');
sameShape(buildingRelocationResult.schema.$defs.RootValidation,buildingDefinitionResult.schema.$defs.RootValidation,'BuildingRelocation/root-validation');
const buildingBuildQuery=entries.find(entry=>entry.name==='building-build-query').model;
const buildingRelocationWriteQuery=entries.find(entry=>entry.name==='building-relocation-write-query').model;
const buildingBuildJournal=entries.find(entry=>entry.name==='operation-journal-record-v23').model.properties.entry.branches;
const newBuildingCommand=structuredClone(buildingBuildCommand);
delete newBuildingCommand.properties.relocation;
newBuildingCommand.maxProperties=Object.keys(newBuildingCommand.properties).length;
sameShape(buildingBuildQuery.properties.command,newBuildingCommand,'BuildingBuild/query');
sameShape(buildingRelocationWriteQuery.properties.command,{...buildingBuildCommand,required:[...buildingBuildCommand.required,'relocation']},'BuildingRelocation/write-query');
for(const kind of ['accepted','commitIntent'])
  sameShape(buildingBuildJournal.find(branch=>branch.properties.kind.const===kind).properties.target,
    buildingBuildCommand,'BuildingBuild/'+kind);
for (const name of ['native-operation-history-capture-v15','operation-lookup-v21']) {
  const schema=schemaNamed(name);
  const checkpoint=schemaNamed('operation-history-checkpoint-v16');
  for (const key of ['BuildingBuildCommand','BuildingBuildQuote','BuildingRelocationSource','BuiltBuilding','BuildingBuildRecordReceipt','BuildingBuildRecord'])
    sameShape(schema.$defs[key],checkpoint.$defs[key],name+'/'+key);
}
sameShape(roadBuildIntent.properties.query,roadDefinitionQuery.model,'RoadBuild/query');
sameShape(roadBuildQuery.model.properties.candidate,roadDefinitionQuery.model,'RoadBuild/candidate');
sameShape(roadBuildQuery.model.properties.candidateVersion,roadBuildIntent.properties.candidateVersion,'RoadBuild/candidate-version');
for(const consumer of ['native-operation-history-capture-v13','operation-lookup-v19'])
  for(const [name,definition] of Object.entries(schemaNamed('operation-history-checkpoint-v14').$defs))
    if(name.startsWith('ZonePaint'))sameShape(schemaNamed(consumer).$defs[name],definition,consumer+'/'+name);
for(const consumer of ['native-operation-history-capture-v14','operation-lookup-v20'])
  for(const [name,definition] of Object.entries(schemaNamed('operation-history-checkpoint-v15').$defs))
    if(name.startsWith('RoadBuild') || name.startsWith('RoadQuery') || name==='BuiltEdge')
      sameShape(schemaNamed(consumer).$defs[name],definition,consumer+'/'+name);
// One private-document envelope for TS, managed game IO and the BCL desktop
// consumer. The 3x expansion plus fixed allowance is the reviewed CP2 proof.
const historyLimits={LegacyMaximumFileBytes:262144,
  MaximumSourceBytes:checkpoint2Schema.$defs.HistorySource.properties.throughBytes.maximum,
  FixedProjectionAllowance:262144+4096};
historyLimits.MaximumFileBytes=3*historyLimits.MaximumSourceBytes+historyLimits.FixedProjectionAllowance;
historyLimits.MaximumTextBytes=historyLimits.MaximumFileBytes-44;
const nativeHistoryLimits={MaximumRequestBytes:4096,Version1MaximumResponseBytes:32768,Version2MaximumResponseBytes:32768,Version3MaximumResponseBytes:49152};
const historyLimitsCs='public static class PrivateHistoryLimits { '+Object.entries(historyLimits)
  .map(([name,value])=>'public const int '+name+' = '+value+';').join(' ')+' }\npublic static class NativeHistoryLimits { '+Object.entries(nativeHistoryLimits)
  .map(([name,value])=>'public const int '+name+' = '+value+';').join(' ')+' }';
for(const key of ['Identity','HistoryContext','HistoryLoad','HistoryRecord'])
  sameShape(checkpoint2Schema.$defs[key],checkpointSchema.$defs[key],'MixedHistory/'+key);
sameShape(checkpoint2Schema.properties.records,checkpointSchema.properties.records,'MixedHistory/records');
const expectedHistorySource2=structuredClone(checkpointSchema.$defs.HistorySource);
expectedHistorySource2.properties.formatVersion={type:'integer',minimum:2,maximum:2};
expectedHistorySource2.properties.journalSchemaRevision={type:'integer',minimum:3,maximum:3};
expectedHistorySource2.properties.selection={type:'string',minLength:42,maxLength:42,const:'confirmedTaskMetadataAndOperationTerminals'};
expectedHistorySource2.properties.throughBytes={type:'integer',minimum:45,maximum:2097152};
expectedHistorySource2.required.push('throughBytes');
sameShape(checkpoint2Schema.$defs.HistorySource,expectedHistorySource2,'MixedHistory/source');
const taskHistoryKinds=['taskCreated','taskGoalRevised','taskStopped'];
sameShape(schemaNamed('native-history-request-v2').$defs.NativeHistoryQuery,
  schemaNamed('native-history-capture-v2').$defs.NativeHistoryQuery,'MixedNative/query');
for(const key of ['HistorySource','HistoryRecord','HistoryContext','HistoryLoad'])
  sameShape(schemaNamed('native-history-capture-v2').$defs[key],checkpoint2Schema.$defs[key],'MixedNative/'+key);
sameShape(schemaNamed('native-history-request-v3').$defs.NativeHistoryQuery,
  schemaNamed('native-history-capture-v3').$defs.NativeHistoryQuery,'DiscoveryNative/query');
const native2QuerySchema=schemaNamed('native-history-request-v2').$defs.NativeHistoryQuery;
const native3QuerySchema=schemaNamed('native-history-request-v3').$defs.NativeHistoryQuery;
const nativeOperationCapture=schemaNamed('native-operation-history-capture');
if (!nativeOperationCapture) throw new Error('操作历史捕获契约缺失');
for (const field of ['Identity','HistorySource','HistoryContext','HistoryLoad','HistoryRecord'])
  sameShape(nativeOperationCapture.$defs[field],checkpointSchema.$defs[field],'OperationHistory/'+field);
sameShape(nativeOperationCapture.$defs.HistorySourceV2,checkpoint2Schema.$defs.HistorySource,'OperationHistory/HistorySourceV2');
for (const field of ['OperationSelector','SubmissionKey'])
  sameShape(nativeOperationCapture.$defs[field],schemaNamed('native-history-request').$defs[field],'OperationHistory/'+field);
const operationLookup5=schemaNamed('operation-lookup-v5');
const priorOperationLookup=schemaNamed('operation-lookup-v4');
for (const [field,definition] of Object.entries(priorOperationLookup.$defs))
  sameShape(operationLookup5.$defs[field],definition,'OperationLookup/'+field);
for (const field of ['OperationHistorySource','HistorySourceV2'])
  sameShape(operationLookup5.$defs[field],nativeOperationCapture.$defs[field],'OperationLookup/'+field);
const revisedOperationLookup=structuredClone(priorOperationLookup.properties);
revisedOperationLookup.result.oneOf.find(branch=>branch.properties.kind.const==='history').properties.source.$ref='#/$defs/OperationHistorySource';
sameShape(operationLookup5.properties,revisedOperationLookup,'OperationLookup/result');
const nativeOperationCapture2=schemaNamed('native-operation-history-capture-v2');
for(const field of ['SaveHistoryRecord','SaveHistoryReceipt','SaveTarget','SaveArtifact','AssetId','Sha256','PositiveSafeInteger','SubmissionKey'])
  sameShape(nativeOperationCapture2.$defs[field],checkpoint3Schema.$defs[field],'OperationSave/'+field);
// Compare the actual finite value domains after resolving local references.
// String bounds on enums and constants are redundant once compilation verifies each literal.
const finiteWireShape=value=>JSON.parse(JSON.stringify(value,(_,node)=>{
  if(node?.type!=='string'||!node.enum&&node.const===undefined)return node;
  const {minLength,maxLength,...finite}=node;
  return finite;
}));
const lookup6Model=entries.find(entry=>entry.name==='operation-lookup-v6').model;
const lookup5Model=entries.find(entry=>entry.name==='operation-lookup-v5').model;
const lookupBranch=(model,kind)=>model.properties.result.branches.find(branch=>branch.properties.kind.const===kind).properties;
const liveSaveModel=lookupBranch(lookup6Model,'live').lookup.branches.find(branch=>branch.properties.kind.const==='saveFound').properties;
const retainedSaveModel=lookupBranch(lookup6Model,'history').lookup.branches.find(branch=>branch.properties.kind.const==='saveFound').properties.record;
const priorLookupShape=structuredClone(lookup6Model);
for(const kind of ['live','history']) {
  const lookup=lookupBranch(priorLookupShape,kind).lookup;
  lookup.branches=lookup.branches.filter(branch=>branch.properties.kind.const!=='saveFound');
}
sameShape(finiteWireShape(priorLookupShape),finiteWireShape(lookup5Model),'OperationSave/priorLookup');
const checkpointSave=entries.find(entry=>entry.name==='operation-history-checkpoint-v3').model.properties.saveRecords.items;
sameShape(finiteWireShape(retainedSaveModel),finiteWireShape(checkpointSave),'OperationSave/published');
sameShape(finiteWireShape(liveSaveModel.target),finiteWireShape(checkpointSave.properties.target),'OperationSave/target');
sameShape(finiteWireShape({...liveSaveModel.receipt,nullable:undefined}),finiteWireShape(checkpointSave.properties.receipt),'OperationSave/receipt');
const lookup7Model=entries.find(entry=>entry.name==='operation-lookup-v7').model;
const retainedAutosaveModel=lookupBranch(lookup7Model,'history').lookup.branches.find(branch=>branch.properties.kind.const==='autosaveFound').properties.record;
const priorAutosaveLookup=structuredClone(lookup7Model);
for(const kind of ['live','history']) {
  const lookup=lookupBranch(priorAutosaveLookup,kind).lookup;
  lookup.branches=lookup.branches.filter(branch=>branch.properties.kind.const!=='autosaveFound');
}
sameShape(priorAutosaveLookup,lookup6Model,'OperationAutosave/priorLookup');
const lookup8Model=entries.find(entry=>entry.name==='operation-lookup-v8').model;
const priorSimulationLookup=structuredClone(lookup8Model);
for (const kind of ['live','history']) {
  const lookup=lookupBranch(priorSimulationLookup,kind).lookup;
  lookup.branches=lookup.branches.filter(branch=>branch.properties.kind.const!=='simulationFound');
}
sameShape(priorSimulationLookup,lookup7Model,'SimulationHistory/priorLookup');
const lookup9Model=entries.find(entry=>entry.name==='operation-lookup-v9').model;
const priorAdvanceLookup=structuredClone(lookup9Model);
for (const kind of ['live','history']) {
  const lookup=lookupBranch(priorAdvanceLookup,kind).lookup;
  lookup.branches=lookup.branches.filter(branch=>branch.properties.kind.const!=='simulationAdvanceFound');
}
sameShape(priorAdvanceLookup,lookup8Model,'AdvanceHistory/priorLookup');
sameShape(finiteWireShape(retainedAutosaveModel),finiteWireShape(entries.find(entry=>entry.name==='operation-history-checkpoint-v4')
  .model.properties.autosaveRecords.items),'OperationAutosave/published');
sameShape(schemaNamed('autosave-settings-query').$defs.AutosaveValues,autosaveJournal.$defs.AutosaveValues,'OperationAutosave/input');
const previousNativeFields=structuredClone(nativeOperationCapture2.properties);
delete previousNativeFields.saveRecord;
previousNativeFields.formatVersion=nativeOperationCapture.properties.formatVersion;
sameShape(previousNativeFields,nativeOperationCapture.properties,'OperationSave/priorCapture');
sameShape(native3QuerySchema.oneOf.slice(0,native2QuerySchema.oneOf.length),native2QuerySchema.oneOf,'DiscoveryNative/priorQueries');
for(const [key,value] of Object.entries(schemaNamed('native-history-capture-v2').$defs)) {
  if(key==='NativeHistoryQuery'||key==='NativeHistoryResult')continue;
  sameShape(schemaNamed('native-history-capture-v3').$defs[key],value,'DiscoveryNative/'+key);
}
sameShape(schemaNamed('native-history-capture-v3').$defs.NativeHistoryResult.oneOf.slice(0,
  schemaNamed('native-history-capture-v2').$defs.NativeHistoryResult.oneOf.length),
  schemaNamed('native-history-capture-v2').$defs.NativeHistoryResult.oneOf,'DiscoveryNative/priorResults');
const stopNames=new Set(['task-stop-query','task-stop-result','task-stop-decision-query','task-stop-decision-lookup']);
if([...stopNames].some(name=>!schemaNamed(name)))throw new Error('停止契约子集不完整');
const stopQuerySchema=schemaNamed('task-stop-query');
const stopResultSchema=schemaNamed('task-stop-result');
const stopDecisionSchema=schemaNamed('task-stop-decision-lookup');
for(const field of ['taskId','expectedControlVersion'])
  sameShape(schemaNamed('task-stop-decision-query').properties[field],stopQuerySchema.properties[field],'StopQuery/'+field);
for(const doc of [stopResultSchema,stopDecisionSchema]) {
  sameShape(doc.$defs.Identity,stopQuerySchema.properties.taskId,'Stop/identity');
  sameShape(doc.$defs.TaskStopSelector,{type:'object',properties:{taskId:{$ref:'#/$defs/Identity'},
    expectedControlVersion:stopQuerySchema.properties.expectedControlVersion},required:stopQuerySchema.required,
    additionalProperties:false},'Stop/selector');
  sameShape(doc.$defs.SubmissionKey,schemaNamed('native-history-capture-v3').$defs.SubmissionKey,'Stop/key');
}
sameShape(stopDecisionSchema.$defs.JournalReceipt,stopResultSchema.$defs.JournalReceipt,'Stop/journal');
for(const field of ['Identity','PositiveSafeInteger','SubmissionKey','ContextSource','TaskDecisionActor','TaskDecision','TaskHistoryDecisionReceipt','HistorySource'])
  sameShape(stopDecisionSchema.$defs[field],schemaNamed('native-history-capture-v3').$defs[field],'StopHistory/'+field);
const taskSubmissionNames=new Set(['task-create-query','task-create-lookup-query','task-create-lookup-query-v2','task-create-result','task-create-decision-lookup',
  'task-goal-revise-query','task-submission-decision-query','task-goal-revision-decision']);
const saveSubmissionNames=new Set(['save-create-query','save-create-query-v2','save-create-query-v3','save-create-result','save-overwrite-query','save-overwrite-query-v2',
  'save-reopen-query','save-reopen-query-v4','save-reopen-query-v5','save-continue-query','new-game-query','game-exit-query','autosave-settings-query','simulation-speed-query','simulation-advance-query','milestone-close-query','development-unlock-query','land-purchase-query','zone-paint-commit-query','road-build-query']);
for(const name of [...taskSubmissionNames,...saveSubmissionNames])
  sameShape(schemaNamed(name).$defs.SubmissionKey,schemaNamed('operation-journal-record-v3').$defs.SubmissionKey,name+'/submissionKey');
for(const name of ['save-create-query-v3','save-overwrite-query-v2'])
  sameShape(schemaNamed(name).$defs.TaskSave,schemaNamed('operation-journal-record-v15').$defs.TaskSave,name+'/task');
sameShape(schemaNamed('task-create-query').$defs.TaskStatedIntent,schemaNamed('operation-journal-record-v3').$defs.TaskStatedIntent,'TaskCreate/intent');
sameShape(schemaNamed('task-goal-revise-query').$defs.TaskStatedIntent,schemaNamed('task-create-query').$defs.TaskStatedIntent,'TaskRevise/intent');
sameShape(schemaNamed('task-create-result').$defs.JournalReceipt,stopResultSchema.$defs.JournalReceipt,'TaskCreate/journal');
const createLookup=schemaNamed('task-create-decision-lookup');
sameShape(createLookup.$defs.TaskCreateResultLookup,schemaNamed('task-create-result').properties.lookup,'TaskCreate/live');
for(const field of ['HistoryStopLookup','TaskHistoryDecisionReceipt','HistorySource','ContextSource'])
  sameShape(createLookup.$defs[field],stopDecisionSchema.$defs[field],'TaskCreateHistory/'+field);
const revisionLookup=schemaNamed('task-goal-revision-decision');
for(const key of ['properties','required','additionalProperties'])
  sameShape(schemaNamed('task-submission-decision-query')[key],schemaNamed('task-create-lookup-query-v2')[key],'TaskDecisionQuery/'+key);
for(const field of ['HistoryStopLookup','TaskHistoryDecisionReceipt','HistorySource','ContextSource','JournalReceipt'])
  sameShape(revisionLookup.$defs[field],createLookup.$defs[field],'TaskReviseHistory/'+field);
sameShape(revisionLookup.properties.result.oneOf[1],createLookup.properties.result.oneOf[1],'TaskReviseHistory/result');
const goalQuery=schemaNamed('task-goal-query');
const goalLookup=schemaNamed('task-goal-lookup');
const nativeGoalQuery=schemaNamed('native-history-request-v2').$defs.NativeHistoryQuery.oneOf.find(branch=>branch.properties.kind.const==='taskGoal');
const {kind: nativeGoalKind,...goalFields}=nativeGoalQuery.properties;
sameShape(goalQuery.$defs.TaskGoalSelector,{type:'object',properties:goalFields,required:Object.keys(goalFields),additionalProperties:false},'TaskGoal/window');
sameShape(goalLookup.$defs.TaskGoalSelector,goalQuery.$defs.TaskGoalSelector,'TaskGoal/selector');
sameShape(goalLookup.$defs.HistorySource,stopDecisionSchema.$defs.HistorySource,'TaskGoal/historySource');
sameShape(goalLookup.$defs.JournalReceipt,stopResultSchema.$defs.JournalReceipt,'TaskGoal/journal');
for(const field of ['text','items']) {
  const nativePage=schemaNamed('native-history-capture-v2').$defs.TaskHistoryGoalPage.oneOf.find(branch=>branch.properties.kind.const===field);
  const publicPage=goalLookup.properties.result.oneOf.find(branch=>branch.properties.kind.const===field);
  sameShape(publicPage.properties[field],nativePage.properties[field],'TaskGoal/'+field);
  sameShape(publicPage.properties.nextOffset,nativePage.properties.nextOffset,'TaskGoal/'+field+'/nextOffset');
}
for(const field of ['instanceId','generation'])
  sameShape(schemaNamed('task-write-context').properties[field],schemaNamed('task-write-context-query').properties[field],'TaskContext/'+field);
sameShape(checkpoint2Schema.$defs.TaskMetadataEntry.oneOf,
  schemaNamed('operation-journal-record-v3').properties.entry.oneOf.filter(branch=>taskHistoryKinds.includes(branch.properties.kind.const)),
  'MixedHistory/TaskMetadataEntry');
const control2=schemaNamed('journal-control-v2');
if(!control2)throw new Error('混合物理控制契约缺失');
const expectedControl2=structuredClone(schemaNamed('journal-control'));
expectedControl2.properties.formatVersion.minimum=2;expectedControl2.properties.formatVersion.maximum=2;
const mixedRoot=expectedControl2.properties.entry.oneOf.find(branch=>branch.properties.kind.const==='root');
mixedRoot.properties.layoutVersion.minimum=2;mixedRoot.properties.layoutVersion.maximum=2;
mixedRoot.properties.journalSchemaRevision={type:'integer',minimum:3,maximum:3};mixedRoot.required.push('journalSchemaRevision');
expectedControl2.properties.entry.oneOf.find(branch=>branch.properties.kind.const==='generation').properties.seedBytes.maximum=2097152;
expectedControl2.$defs.SourceCut.properties.throughBytes.maximum=2097152;
for(const key of ['properties','$defs','required','additionalProperties'])sameShape(control2[key],expectedControl2[key],'MixedControl/'+key);
for(const name of ['operation-history-checkpoint','operation-lookup-v3','operation-lookup-v4','native-history-capture']) {
  for(const key of ['Identity','HistorySource','HistoryContext','HistoryLoad','HistoryRecord'])
    sameShape(schemaNamed(name).$defs[key],checkpointSchema.$defs[key],name+'/'+key);
}
for(const name of ['operation-query-v3','operation-lookup-v3','operation-lookup-v4','native-history-request']) {
  sameShape(schemaNamed(name).$defs.OperationSelector,schemaNamed('operation-query-v2').properties.selector,name+'/selector');
  sameShape(schemaNamed(name).$defs.Identity,schemaNamed('operation-query-v2').$defs.Identity,name+'/Identity');
}
sameShape(checkpointSchema.$defs.HistoryContext,schemaNamed('operation-journal-record-v2').$defs.ContextSource,'HistoryContext');
// Mixed records preserve the declared Load facts. Actor provenance is the only
// addition to accepted; metadata branches do not alter the old record identity.
const mixedJournal=schemaNamed('operation-journal-record-v3');
if(!mixedJournal)throw new Error('混合日志契约缺失');
for(const key of ['sequence','environmentId'])
  sameShape(mixedJournal.properties[key],schemaNamed('operation-journal-record-v2').properties[key],'MixedJournal/'+key);
sameShape(mixedJournal.required,schemaNamed('operation-journal-record-v2').required,'MixedJournal/required');
sameShape(mixedJournal.additionalProperties,schemaNamed('operation-journal-record-v2').additionalProperties,'MixedJournal/closed');
for(const [key,value] of Object.entries(schemaNamed('operation-journal-record-v2').$defs))
  sameShape(mixedJournal.$defs[key],value,'MixedJournal/'+key);
for(const previous of schemaNamed('operation-journal-record-v2').properties.entry.oneOf) {
  const branch=structuredClone(mixedJournal.properties.entry.oneOf.find(item=>item.properties.kind.const===previous.properties.kind.const));
  if(!branch)throw new Error('混合日志缺少原操作阶段');
  if(previous.properties.kind.const==='accepted') {
    delete branch.properties.actorIdentity;
    branch.required=branch.required.filter(key=>key!=='actorIdentity');
  }
  sameShape(branch,previous,'MixedJournal/'+previous.properties.kind.const);
}
sameShape(schemaNamed('operation-lookup-v3').$defs.LiveLookup,schemaNamed('operation-lookup-v2').properties.lookup,'LiveLookup');
sameShape(schemaNamed('operation-lookup-v3').$defs.LoadObservation,schemaNamed('operation-lookup-v2').$defs.LoadObservation,'LiveLoadObservation');
// Retention changes only the live missing-coverage reason. Historical values,
// selectors and existing live facts keep their previously declared shapes.
const retainedLive=structuredClone(schemaNamed('operation-lookup-v4').$defs.LiveLookup);
const retainedReasons=retainedLive.oneOf.find(branch=>branch.properties.kind.const==='unavailable').properties.reason;
const previousReasons=schemaNamed('operation-lookup-v3').$defs.LiveLookup.oneOf.find(branch=>branch.properties.kind.const==='unavailable').properties.reason;
sameShape(retainedReasons.enum,[...previousReasons.enum,'RETENTION_NOT_COVERED'],'RetentionReason');
retainedReasons.enum=previousReasons.enum;
sameShape(retainedLive,schemaNamed('operation-lookup-v3').$defs.LiveLookup,'RetainedLiveLookup');
sameShape(schemaNamed('operation-lookup-v4').$defs.LoadObservation,schemaNamed('operation-lookup-v3').$defs.LoadObservation,'RetainedLoadObservation');
const guidanceOutputs=new Set(['guidance-search-result','guidance-document']);
const guidanceSearch=schemaNamed('guidance-search-result');
const guidanceDocument=schemaNamed('guidance-document');
if (!guidanceSearch || !guidanceDocument) throw new Error('公开指南契约子集不完整');
for(const name of ['guidance-search-query','guidance-query','guidance-document'])
  sameShape(schemaNamed(name)?.$defs.Language,guidanceSearch.$defs.Language,name+'/Language');
sameShape(guidanceSearch.$defs.CapabilityReference,guidanceDocument.$defs.CapabilityReference,'GuidanceCapabilityReference');
for(const [key,value] of Object.entries(guidanceSearch.$defs.GuidanceSummary.properties))
  sameShape(value,guidanceDocument.properties[key],'GuidanceSummary/'+key);
const checkpointModel=entries.find(e=>e.name==='operation-history-checkpoint').model;
const checkpoint2Model=entries.find(e=>e.name==='operation-history-checkpoint-v2').model;
const checkpoint3Model=entries.find(e=>e.name==='operation-history-checkpoint-v3').model;
const autosaveHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v4').model.properties.autosaveRecords.items;
const simulationHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v5').model.properties.simulationRecords.items;
const advanceHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v6').model.properties.advanceRecords.items;
const milestoneHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v7').model.properties.milestoneRecords.items;
const landPurchaseHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v9').model.properties.landPurchaseRecords.items;
const exitHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v12').model.properties.gameExitRecords.items;
const namingHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v13').model.properties.objectNameRecords.items;
const zonePaintHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v14').model.properties.zonePaintRecords.items;
const roadBuildHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v15').model.properties.roadBuildRecords.items;
const buildingBuildHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v16').model.properties.buildingBuildRecords.items;
const roadBuildHistoryV2=entries.find(e=>e.name==='operation-history-checkpoint-v17').model.properties.roadBuildRecords.items;
const roadBuildReceiptV2=roadBuildHistoryV2.properties.receipt;
const roadReplacement=roadBuildReceiptV2.properties.replacements.items;
for (const name of ['native-operation-history-capture-v16','operation-lookup-v22','operation-journal-record-v24'])
  for (const key of ['RoadBuildEntityRef','RoadBuildReplacement'])
    sameShape(schemaNamed(name).$defs[key],schemaNamed('operation-history-checkpoint-v17').$defs[key],name+'/'+key);
sameShape(buildingBuildHistoryModel.properties.target,buildingBuildCommand,'BuildingBuild/history-target');
const fixedUpgradeHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v18').model.properties.fixedUpgradeRecords.items;
const fixedUpgradeCommandModel=entries.find(e=>e.name==='fixed-upgrade-install-command').model;
sameShape(fixedUpgradeHistoryModel.properties.target,fixedUpgradeCommandModel,'FixedUpgrade/history-target');
for (const name of ['operation-journal-record-v25','operation-lookup-v23','native-operation-history-capture-v17','fixed-upgrade-install-query'])
  for (const key of ['FixedUpgradeInstallCommand','BuiltBuilding','BuildingBuildQuote'])
    sameShape(schemaNamed(name).$defs[key],schemaNamed('operation-history-checkpoint-v18').$defs[key],name+'/'+key);
const signedUpgradeHistory=entries.find(e=>e.name==='operation-history-checkpoint-v21').model.properties.fixedUpgradeRecords.items;
const signedUpgradeCommand=entries.find(e=>e.name==='fixed-upgrade-install-command-v2').model;
sameShape(signedUpgradeHistory.properties.target,signedUpgradeCommand,'FixedUpgrade/signed-history-target');
for (const name of ['fixed-upgrade-install-query-v2','operation-journal-record-v28','native-operation-history-capture-v20','operation-lookup-v26'])
  for (const key of ['FixedUpgradeInstallCommandV2','FixedUpgradeQuoteV2'])
    sameShape(schemaNamed(name).$defs[key],schemaNamed('operation-history-checkpoint-v21').$defs[key],name+'/'+key);
for (const name of ['native-operation-history-capture-v20','operation-lookup-v26'])
  for (const key of ['FixedUpgradeRecordV2','FixedUpgradeRecordReceiptV2'])
    sameShape(schemaNamed(name).$defs[key],schemaNamed('operation-history-checkpoint-v21').$defs[key],name+'/'+key);
sameShape(schemaNamed('operation-journal-record-v28').properties.entry.oneOf.find(branch=>branch.properties.kind.const==='fixedUpgradeTerminal').properties.charge,
  schemaNamed('operation-history-checkpoint-v21').$defs.FixedUpgradeRecordReceiptV2.properties.charge,'FixedUpgrade/journal-settlement');
const zoningHistory=entries.find(e=>e.name==='operation-history-checkpoint-v19').model.properties.roadZoningRecords.items;
const zoningQuery=entries.find(e=>e.name==='road-zoning-preflight-query').model;
sameShape(zoningHistory.properties.target.properties.query,zoningQuery,'RoadZoning/history-query');
sameShape(entries.find(e=>e.name==='road-zoning-commit-query').model.properties.candidate,zoningQuery,'RoadZoning/commit-query');
sameShape(entries.find(e=>e.name==='road-zoning-commit-query-v2').model.properties.candidate,zoningQuery,'RoadZoning/commit-query-v2');
sameShape(schemaNamed('operation-journal-record-v26').$defs.RoadZoningCommand,
  schemaNamed('operation-history-checkpoint-v19').$defs.RoadZoningCommand,'RoadZoning/journal-target');
for (const name of ['operation-lookup-v24','native-operation-history-capture-v18'])
  for (const key of ['RoadZoningCommand','RoadZoningRecord','RoadZoningRecordReceipt'])
    sameShape(schemaNamed(name).$defs[key],schemaNamed('operation-history-checkpoint-v19').$defs[key],name+'/'+key);
const settledZoningHistory=entries.find(e=>e.name==='operation-history-checkpoint-v20').model.properties.roadZoningRecords.items;
sameShape(settledZoningHistory.properties.target.properties.query,zoningQuery,'RoadZoning/settlement-history-query');
sameShape(schemaNamed('operation-journal-record-v27').$defs.RoadZoningCommand,
  schemaNamed('operation-history-checkpoint-v20').$defs.RoadZoningCommand,'RoadZoning/settlement-journal-target');
for (const name of ['native-operation-history-capture-v19','operation-lookup-v25'])
  for (const key of ['RoadZoningCommand','RoadZoningRecord','RoadZoningRecordReceipt'])
    sameShape(schemaNamed(name).$defs[key],schemaNamed('operation-history-checkpoint-v20').$defs[key],name+'/'+key);
const developmentHistoryModel=entries.find(e=>e.name==='operation-history-checkpoint-v8').model.properties.developmentRecords.items;
const native2QueryModel=entries.find(e=>e.name==='native-history-request-v2').model.properties.query;
const native2ResultModel=entries.find(e=>e.name==='native-history-capture-v2').model.properties.result;
const native3QueryModel=entries.find(e=>e.name==='native-history-request-v3').model.properties.query;
const selectorModel=entries.find(e=>e.name==='operation-query-v3').model.properties.selector;
const journalControlModel=entries.find(e=>e.name==='journal-control').model;
const guidanceSearchModel=entries.find(e=>e.name==='guidance-search-result').model;
const mixedJournalModel=entries.find(e=>e.name==='operation-journal-record-v3').model;
const mixedCreated=mixedJournalModel.properties.entry.branches.find(branch=>branch.properties.kind.const==='taskCreated');
const stopQueryModel=entries.find(e=>e.name==='task-stop-query').model;
const stopResultModel=entries.find(e=>e.name==='task-stop-result').model;
const stopDecisionModel=entries.find(e=>e.name==='task-stop-decision-lookup').model;
const stopLiveLookup=stopDecisionModel.properties.result.branches.find(branch=>branch.properties.kind.const==='live').properties.lookup;
const stopHistoryLookup=stopDecisionModel.properties.result.branches.find(branch=>branch.properties.kind.const==='history').properties.lookup;
const revisionDecisionModel=entries.find(e=>e.name==='task-goal-revision-decision').model;
const revisionLiveLookup=revisionDecisionModel.properties.result.branches.find(branch=>branch.properties.kind.const==='live').properties.lookup;
const modulePageModel=entries.find(e=>e.name==='module-runtime-page').model;
const modulePage=modulePageModel.branches.find(branch=>branch.properties.kind.const==='page');
const mixedControlModel=entries.find(e=>e.name==='journal-control-v2').model;
const servicePolicyCheckpoint=entries.find(e=>e.name==='operation-history-checkpoint-v22');
const servicePolicyRecord=servicePolicyCheckpoint.model.properties.buildingServicePolicyRecords.items;
const serviceDistrictRecord=entries.find(e=>e.name==='operation-history-checkpoint-v23').model.properties.buildingServiceDistrictRecords.items;
for (const name of ['ServiceBuilding','BuildingServicePolicyCommand'])
  sameShape(schemaNamed('building-service-policy-set-query').$defs[name], servicePolicyCheckpoint.schema.$defs[name], 'ServicePolicy/'+name);
const lineFareRecord=entries.find(e=>e.name==='operation-history-checkpoint-v24').model.properties.transportLineFareRecords.items;
const vehicleSelectionRecord=entries.find(e=>e.name==='operation-history-checkpoint-v25').model.properties.transportVehicleSelectionRecords.items;
const lineServiceRecord=entries.find(e=>e.name==='operation-history-checkpoint-v26').model.properties.transportLineServiceRecords.items;
const lineVehicleCountRecord=entries.find(e=>e.name==='operation-history-checkpoint-v27').model.properties.transportLineVehicleCountRecords.items;
const sharedTypes={HistorySource:checkpointModel.properties.source,HistoryRecord:checkpointModel.properties.records.items,
  TransportLineServiceCommand:lineServiceRecord.properties.target,
  TransportLineServiceRecord:lineServiceRecord,
  TransportLineServiceReceipt:lineServiceRecord.properties.receipt,
  TransportLineVehicleCountCommand:lineVehicleCountRecord.properties.target,
  TransportLineVehicleCountRecord:lineVehicleCountRecord,
  TransportLineVehicleCountReceipt:lineVehicleCountRecord.properties.receipt,
  TransportVehicleSelectionCommand:vehicleSelectionRecord.properties.target,
  TransportVehicleSelectionRecord:vehicleSelectionRecord,
  TransportVehicleSelectionReceipt:vehicleSelectionRecord.properties.receipt,
  TransportLineFareCommand:lineFareRecord.properties.target,
  TransportLineFareRecord:lineFareRecord,
  TransportLineFareReceipt:lineFareRecord.properties.receipt,
  BuildingServiceDistrictCommand:serviceDistrictRecord.properties.target,
  BuildingServiceDistrictRecord:serviceDistrictRecord,
  BuildingServiceDistrictReceipt:serviceDistrictRecord.properties.receipt,
  BuildingServicePolicyCommand:servicePolicyRecord.properties.target,
  BuildingServicePolicyRecord:servicePolicyRecord,
  BuildingServicePolicyReceipt:servicePolicyRecord.properties.receipt,
  OperationHistoryCheckpointV2:checkpoint2Model,SaveHistoryRecord:checkpoint3Model.properties.saveRecords.items,
  OperationHistoryCheckpointV10TaskResumeProofsItem:entries.find(e=>e.name==='operation-history-checkpoint-v10').model.properties.taskResumeProofs.items,
  OperationHistoryCheckpointV11LoadReasonsItem:entries.find(e=>e.name==='operation-history-checkpoint-v11').model.properties.loadReasons.items,
  GameExitRecord:exitHistoryModel,
  GameExitRecordTarget:exitHistoryModel.properties.target,
  GameExitRecordReceipt:exitHistoryModel.properties.receipt,
  GameExitRecordNativeHost:exitHistoryModel.properties.nativeHost,
  ObjectNameChangeRecord:namingHistoryModel,
  ObjectNameChangeRecordTarget:namingHistoryModel.properties.target,
  ObjectNameChangeRecordReceipt:namingHistoryModel.properties.receipt,
  ObjectNameChangeReadback:namingHistoryModel.properties.receipt.properties.readback,
  ZonePaintQuery:zonePaintSelectionModel,
  ZonePaintRecord:zonePaintHistoryModel,
  ZonePaintRecordTarget:zonePaintHistoryModel.properties.target,
  ZonePaintRecordReceipt:zonePaintHistoryModel.properties.receipt,
  RoadBuildRecord:roadBuildHistoryModel,
  RoadBuildRecordTarget:roadBuildHistoryModel.properties.target,
  RoadBuildRecordQuery:roadBuildHistoryModel.properties.target.properties.query,
  RoadBuildRecordReceipt:roadBuildHistoryModel.properties.receipt,
  RoadBuildRecordV2:roadBuildHistoryV2,
  RoadBuildReceiptV2:roadBuildReceiptV2,
  RoadBuildReplacement:roadReplacement,
  BuildingBuildCommand:buildingBuildCommand,
  BuildingBuildRecord:buildingBuildHistoryModel,
  BuildingBuildRecordReceipt:buildingBuildHistoryModel.properties.receipt,
  FixedUpgradeInstallCommand:fixedUpgradeCommandModel,
  FixedUpgradeRecord:fixedUpgradeHistoryModel,
  FixedUpgradeRecordReceipt:fixedUpgradeHistoryModel.properties.receipt,
  FixedUpgradeInstallCommandV2:signedUpgradeCommand,
  FixedUpgradeRecordV2:signedUpgradeHistory,
  FixedUpgradeRecordReceiptV2:signedUpgradeHistory.properties.receipt,
  RoadZoningPreflightQuery:zoningQuery,
  RoadZoningCommand:zoningHistory.properties.target,
  RoadZoningRecord:zoningHistory,
  RoadZoningRecordReceipt:zoningHistory.properties.receipt,
  RoadZoningCommandV2:settledZoningHistory.properties.target,
  RoadZoningRecordV2:settledZoningHistory,
  RoadZoningRecordReceiptV2:settledZoningHistory.properties.receipt,
  GameExitProcessObservation:entries.find(e=>e.name==='native-operation-history-capture-v11').model.properties.processObservation,
  SaveHistoryRecordTarget:checkpoint3Model.properties.saveRecords.items.properties.target,
  SaveHistoryRecordReceipt:checkpoint3Model.properties.saveRecords.items.properties.receipt,
  AutosaveHistoryRecord:autosaveHistoryModel,
  AutosaveHistoryRecordTarget:autosaveHistoryModel.properties.target,
  AutosaveHistoryRecordReceipt:autosaveHistoryModel.properties.receipt,
  AutosaveHistoryValues:autosaveHistoryModel.properties.target.properties.expected,
  SimulationSpeedRecord:simulationHistoryModel,
  SimulationSpeedRecordTarget:simulationHistoryModel.properties.target,
  SimulationSpeedRecordReceipt:simulationHistoryModel.properties.receipt,
  SimulationAdvanceRecord:advanceHistoryModel,
  SimulationAdvanceRecordTarget:advanceHistoryModel.properties.target,
  SimulationAdvanceRecordReceipt:advanceHistoryModel.properties.receipt,
  SimulationAdvanceRecordEvidence:advanceHistoryModel.properties.receipt.properties.evidence,
  MilestoneCloseRecord:milestoneHistoryModel,
  MilestoneCloseRecordTarget:milestoneHistoryModel.properties.target,
  MilestoneCloseRecordReceipt:milestoneHistoryModel.properties.receipt,
  LandPurchaseRecord:landPurchaseHistoryModel,
  LandPurchaseRecordTarget:landPurchaseHistoryModel.properties.target,
  LandPurchaseRecordReceipt:landPurchaseHistoryModel.properties.receipt,
  LandPurchaseRecordEvidence:landPurchaseHistoryModel.properties.receipt.properties.evidence,
  DevelopmentUnlockRecord:developmentHistoryModel,
  DevelopmentUnlockRecordTarget:developmentHistoryModel.properties.target,
  DevelopmentUnlockRecordReceipt:developmentHistoryModel.properties.receipt,
  DevelopmentUnlockRecordPoints:developmentHistoryModel.properties.receipt.properties.points,
  HistorySourceV2:checkpoint2Model.properties.source,TaskMetadataRow:checkpoint2Model.properties.taskRecords.items,
  OperationHistorySource:entries.find(e=>e.name==='native-operation-history-capture').model.properties.source,
  OperationHistoryLookup:entries.find(e=>e.name==='native-operation-capture').model.properties.lookup,
  TaskMetadataEntry:checkpoint2Model.properties.taskRecords.items.properties.entry,
  NativeHistoryQuery:native2QueryModel,
  NativeHistoryQueryV3:native3QueryModel,
  TaskHistorySummary:native2ResultModel.branches.find(branch=>branch.properties.kind.const==='task').properties.summary,
  TaskHistoryDecisionReceipt:native2ResultModel.branches.find(branch=>branch.properties.kind.const==='taskDecision').properties.receipt,
  TaskHistoryGoalPage:native2ResultModel.branches.find(branch=>branch.properties.kind.const==='taskGoal').properties.page,
  HistoryContext:checkpointModel.properties.records.items.properties.sourceContext,
  HistoryLoad:checkpointModel.properties.records.items.properties.load,OperationSelector:selectorModel,
  OperationSubmissionKey:selectorModel.branches[1].properties.submissionKey,
  JournalSourceCut:journalControlModel.properties.entry.branches.find(branch=>branch.properties.kind.const==='preparing').properties.source,
  JournalSourceCutV2:mixedControlModel.properties.entry.branches.find(branch=>branch.properties.kind.const==='preparing').properties.source,
  OperationActorIdentity:mixedJournalModel.properties.entry.branches.find(branch=>branch.properties.kind.const==='accepted').properties.actorIdentity,
  TaskDecision:mixedCreated.properties.decision,TaskDecisionActor:mixedCreated.properties.decision.properties.actor,
  TaskStatedIntent:mixedCreated.properties.goal,
  GuidanceSummary:guidanceSearchModel.properties.results.items,
  GuidanceCapabilityReference:guidanceSearchModel.properties.results.items.properties.capabilityRefs.items,
  TaskStopSelector:stopQueryModel,TaskStopLookup:stopResultModel.properties.lookup,
  TaskStopReceipt:stopResultModel.properties.lookup.branches[0].properties.receipt,
  TaskJournalReceipt:stopResultModel.properties.lookup.branches[0].properties.receipt.properties.journal,
  TaskStopDecisionReceipt:stopLiveLookup.branches[0].properties.receipt,
  TaskStopLiveLookup:stopLiveLookup,TaskDecisionHistoryLookup:stopHistoryLookup,
  TaskCreateResultLookup:entries.find(e=>e.name==='task-create-result').model.properties.lookup,
  TaskGoalRevisionReceipt:revisionLiveLookup.branches[0].properties.receipt,
  TaskGoalSelector:entries.find(e=>e.name==='task-goal-query').model.properties.selector,
  ModuleRuntimeSnapshot:modulePage.properties.snapshot,
  ModuleRuntimeCoverage:modulePage.properties.snapshot.properties.coverage,
  ModuleRuntimeRow:modulePage.properties.entries.items,
  ModuleRuntimeFieldIssue:modulePage.properties.entries.items.properties.fieldIssues.items};
// Names are a code-generation convenience, never an immutable schema identity.
const sharedTypeNames=new Map(Object.entries(sharedTypes).map(([name,model])=>[modelShape(model),name]));
sharedTypeNames.set(modelShape(roadDefinitionQuery.model),'RoadDefinitionQueryV14');
sharedTypeNames.set(modelShape(buildingBuildQuery.properties.command),'BuildingBuildCommand');
sharedTypeNames.set(modelShape(buildingRelocationWriteQuery.properties.command),'BuildingBuildCommand');
sharedTypeNames.set(modelShape(buildingDefinitionResult.model.branches[0].properties.rootValidation),'BuildingDefinitionResultV5ObservedRootValidation');
const lookup6History=lookupBranch(lookup6Model,'history');
for(const [name,model] of Object.entries({
  OperationSelector:lookup6Model.properties.selector, OperationHistorySource:lookup6History.source,
  HistoryRecord:lookup6History.lookup.branches.find(branch=>branch.properties.kind.const==='found').properties.record,
  SaveHistoryRecord:retainedSaveModel, SaveHistoryRecordReceipt:liveSaveModel.receipt, AutosaveHistoryRecord:retainedAutosaveModel
})) sharedTypeNames.set(modelShape(model),name);
const allowedBoundaries = new Set(['wire-request:/properties/arguments:registeredInput','wire-result:/properties/result:registeredOutput','capability-description:/properties/inputSchema:schemaDocument','capability-description:/properties/outputSchema:schemaDocument']);
for (const b of config.boundaries) if (!allowedBoundaries.has(b.schema+':'+b.path+':'+b.kind)) throw new Error('边界专用值不允许用于普通DTO');
const declarations=currentIdentities.declarations;
// Missing locks are errors. The reviewed initial semantic baseline is tracked;
// normal generation never bootstraps or resets an existing identity history.
const identities=reconcileContractIdentities(currentIdentities,
  JSON.parse(fs.readFileSync(path.join(root,'contracts/schema-identities.generated.json'),'utf8')),
  JSON.parse(fs.readFileSync(path.join(root,'contracts/semantic-identities.generated.json'),'utf8')));
const pascal=s=>s.split(/[^a-zA-Z0-9]+/).filter(Boolean).map(v=>v[0].toUpperCase()+v.slice(1)).join('');
const q=JSON.stringify;
function tsType(s) {
  let t;
  switch(s.type){
    case 'object': t=s.boundary?'Record<string, JsonValue>':'{ '+Object.entries(s.properties).map(([k,v])=>'readonly '+q(k)+(s.required.includes(k)?'':'?')+': '+tsType(v)).join('; ')+' }';break;
    case 'array':t='ReadonlyArray<'+tsType(s.items)+'>';break;
    case 'string':t=s.const!==undefined?q(s.const):s.enum?s.enum.map(q).join(' | '):'string';break;
    case 'integer':case 'number':t='number';break;
    case 'boolean':t='boolean';break;
    case 'null':t='null';break;
    case 'union':t=s.branches.map(tsType).join(' | ');break;
    default:throw new Error('未知类型');
  }
  return s.nullable?'('+t+') | null':t;
}
const tsHeader = '// 此文件由 tools/contracts/generate.mjs 生成；修改源 schema / 声明后重新生成。';
function tsDataTable(name, type, adapterImport, entries) {
  // Shared values are immutable. Keep member order because validation reports the first failure.
  const references = new Map();
  const constants = [];
  function reference(value) {
    if (value === null || typeof value !== 'object') return q(value);
    const expression = Array.isArray(value)
      ? '[' + value.map(reference).join(',') + ']'
      : '{' + Object.entries(value).map(([key, child]) => '[' + q(key) + ']:' + reference(child)).join(',') + '}';
    const known = references.get(expression);
    if (known !== undefined) return known;
    const id = 'value' + references.size;
    references.set(expression, id);
    constants.push('const ' + id + ' = ' + expression + ' as const;');
    return id;
  }

  const root = reference(Object.fromEntries(entries));
  return [tsHeader, adapterImport, ...constants, 'export const ' + name + ': ' + type + ' = deepFreeze(' + root + ');', ''].join('\n');
}
const tsSchemaDocuments = tsDataTable('schemaById', 'Readonly<Record<string, Readonly<Record<string, unknown>>>>',
  "import { deepFreeze } from './runtime.js';", entries.map(e => [e.schema.$id, e.schema]));
const tsValidationModels = tsDataTable('models', 'Readonly<Record<string, SchemaNode>>',
  "import { deepFreeze, type SchemaNode } from './runtime.js';", entries.map(e => [e.schema.$id, e.model]));
const ts = [
  tsHeader,
  "import { createValidator, deepFreeze, ContractValidationError } from './runtime.js';",
  "import type { JsonValue, CapabilityDeclaration, RegisteredBinding } from './runtime.js';",
  "import { schemaById } from './schema-documents.generated.js';",
  "import { models } from './validation-models.generated.js';",
  "export * from './runtime.js';",
  "export { schemaById };",
  'export const schemaIds = '+q(Object.fromEntries(entries.map(e=>[pascal(e.name),e.schema.$id])))+' as const;',
  'const declarations: readonly CapabilityDeclaration[] = deepFreeze('+q(declarations)+');',
  'export const validateContract = createValidator(models, schemaById, declarations);',
  'export function requireContract(id: string, value: unknown, binding?: RegisteredBinding): void { const result=validateContract(id,value,binding); if(!result.valid)throw new ContractValidationError(result.issues); }',
  'export const capabilities = Object.freeze(declarations.map(c => Object.freeze({ ...c, inputSchema: schemaById[c.inputId]!, outputSchema: schemaById[c.outputId]!, validateInput: (value: unknown) => validateContract(c.inputId, value), validateOutput: (value: unknown) => validateContract(c.outputId, value) })));',
  ...entries.map(e=>'export type '+pascal(e.name)+' = '+tsType(e.model)+';'),
  ...Object.entries(sharedTypes).filter(([name])=>!entries.some(entry=>pascal(entry.name)===name))
    .map(([name,model])=>'export type '+name+' = '+tsType(model)+';'),
  'export const nativeHistoryLimits = Object.freeze('+JSON.stringify(nativeHistoryLimits)+' as const);',
  'export const controlTransportProfile = Object.freeze('+JSON.stringify(controlTransportProfile)+' as const);',
  ''
].join('\n');

const csString=s=>'@"'+s.replaceAll('"','""')+'"';
const controlProfileCs=['// <auto-generated/>','namespace SkylinesLink.Contracts {',
  'public static class ControlTransportProfile { '+Object.entries(controlTransportProfile).map(([name,value])=>
    'public const '+(typeof value==='string'?'string ':'int ')+pascal(name)+' = '+(typeof value==='string'?csString(value):value)+';').join(' ')+' }','}',''].join('\n');
function nodeCs(s, child = nodeCs) {
  const p=['Type = '+csString(s.type)];
  if(s.nullable)p.push('Nullable = true');
  if(s.boundary)p.push('Boundary = '+csString(s.boundary));
  for(const key of ['maxProperties','minItems','maxItems','minLength','maxLength'])if(s[key]!==undefined)p.push(pascal(key)+' = '+s[key]);
  for(const key of ['minimum','maximum'])if(s[key]!==undefined)p.push(pascal(key)+' = '+s[key]+'d');
  if(s.const!==undefined)p.push('Const = '+csString(s.const));
  if(s.stringRule)p.push('StringRule = '+csString(s.stringRule));
  if(s.enum)p.push('Enum = new string[] { '+s.enum.map(csString).join(', ')+' }');
  if(s.required)p.push('Required = new string[] { '+s.required.map(csString).join(', ')+' }');
  if(s.properties)p.push('Properties = new Dictionary<string, SchemaNode>(StringComparer.Ordinal) { '+Object.entries(s.properties).map(([k,v])=>'{ '+csString(k)+', '+child(v)+' }').join(', ')+' }');
  if(s.items)p.push('Items = '+child(s.items));
  if(s.branches)p.push('Branches = new SchemaNode[] { '+s.branches.map(branch=>child(branch)).join(', ')+' }');
  if(s.decimal)p.push('Decimal = new DecimalRule { Signed = '+s.decimal.signed+', Scale = '+s.decimal.scale+', MaxDigits = '+s.decimal.maxDigits+' }');
  return 'new SchemaNode { '+p.join(', ')+' }';
}
const modelLocals = new Map();
function catalogNodeCs(model) {
  // Preserve property, required-field, and branch order because validation
  // reports the first failing path. Only identical models share a node.
  const key = q(model);
  const existing = modelLocals.get(key);
  if (existing) return existing.name;
  const initializer = nodeCs(model, catalogNodeCs);
  const name = 'model' + modelLocals.size;
  modelLocals.set(key, { name, initializer });
  return name;
}
const catalogRoots = entries.map(e=>'{ '+csString(e.schema.$id)+', '+catalogNodeCs(e.model)+' }');
const managedHeader=[
  '// <auto-generated/>', '#nullable enable',
  'using System;', 'using System.Collections.Generic;', 'using System.Linq;', 'using Newtonsoft.Json.Linq;',
  'namespace SkylinesLink.Contracts {',
];
const catalogCs=[
  ...managedHeader,
  historyLimitsCs,
  'public static class SchemaIds {',...entries.map(e=>'public const string '+pascal(e.name)+' = '+csString(e.schema.$id)+';'),'}',
  'public static class ContractCatalog {',
  'private static readonly IReadOnlyDictionary<string, SchemaNode> Models = CreateModels();',
  'private static IReadOnlyDictionary<string, SchemaNode> CreateModels() {',
  ...[...modelLocals.values()].map(({name, initializer})=>'var '+name+' = '+initializer+';'),
  'return new Dictionary<string, SchemaNode>(StringComparer.Ordinal) { '+catalogRoots.join(', ')+' };',
  '}',
  'private static JToken? ParseSchema(string id) { switch (id) {',
  ...entries.map(e=>'case '+csString(e.schema.$id)+': return JToken.Parse('+csString(q(e.schema))+');'),
  'default: return null; } }',
  'private static readonly Func<string,JToken?> ReadSchema = ParseSchema;',
  'public static IReadOnlyList<CapabilityDeclaration> Capabilities { get; } = Array.AsReadOnly(new CapabilityDeclaration[] { '+declarations.map(d=>'new CapabilityDeclaration('+[d.id,d.toolName,d.schemaRevision,d.description,d.effect,d.inputId,d.outputId].map(csString).join(', ')+')').join(', ')+' });',
  'public static JToken GetSchema(string id) => ParseSchema(id ?? throw new ArgumentNullException(nameof(id))) ?? throw new ArgumentException("未知schema", nameof(id));',
  'public static ValidationResult Validate(string id, JToken value, RegisteredBinding? binding = null) => ContractValidator.Validate(id, value, binding, Models, ReadSchema, Capabilities);',
  'public static JToken ParseAndValidate(string id, string json, RegisteredBinding? binding = null) { var value = '+
    entries.filter(e=>e.name.startsWith('operation-history-checkpoint-v')).map(e=>'id == SchemaIds.'+pascal(e.name)).join(' || ')+
    ' ? ContractJson.ParseMixedHistoryCheckpoint(json) : ContractJson.Parse(json); Require(id, value, binding); return value; }',
  'public static void Require(string id, JToken value, RegisteredBinding? binding = null) { var result = Validate(id, value, binding); if (!result.Valid) throw new ContractValidationException(result.Issues); }',
  ...['Source','Record'].map(part=>'internal static void RequireHistory'+part+'(JToken value) { var root=Models[SchemaIds.OperationHistoryCheckpoint]; var model='+ (part==='Source'?'root.Properties["source"]':'root.Properties["records"].Items!')+'; var result=ContractValidator.Validate(SchemaIds.OperationHistoryCheckpoint,value,null,Models,ReadSchema,Capabilities,model); if(!result.Valid) throw new ContractValidationException(result.Issues); }'),
  '}','}','',
].join('\n');
const classes=[], methods=[], registeredNames=new Set();
function register(s,name,shared=false) {
  if(shared && sharedTypeNames.has(modelShape(s))) { name=sharedTypeNames.get(modelShape(s)); s.csName=name; if(registeredNames.has(name))return; }
  if(s.type==='object'&&!s.boundary) {
    if(registeredNames.has(name))throw new Error('派生类型重名：'+name);registeredNames.add(name);s.csName=name;
    const propNames=new Set();
    for(const [k,v] of Object.entries(s.properties)){const n=pascal(k);if(!n||propNames.has(n))throw new Error('C#属性名冲突');propNames.add(n);register(v,name+n,shared);}
    classes.push('public sealed class '+name+' { '+Object.entries(s.properties).map(([k,v])=>'public '+(s.required.includes(k)?csType(v):'Optional<'+csType(v)+'>')+' '+pascal(k)+' { get; set; }'+(s.required.includes(k)&&!['boolean','number','integer'].includes(v.type)?' = default!;':'')).join(' ')+' }');
    methods.push('private static '+name+' Read'+name+'(JToken t) => new '+name+' { '+Object.entries(s.properties).map(([k,v])=>pascal(k)+' = '+(s.required.includes(k)?decode(v,'t['+csString(k)+']!'):'((JObject)t).TryGetValue('+csString(k)+', StringComparison.Ordinal, out var p'+pascal(k)+') ? new Optional<'+csType(v)+'>( '+decode(v,'p'+pascal(k))+') : Optional<'+csType(v)+'>.Missing')).join(', ')+' };');
    const writes=Object.entries(s.properties).map(([k,v])=>s.required.includes(k)?'o.Add('+csString(k)+', '+encode(v,'v.'+pascal(k))+');':'if(v.'+pascal(k)+'.HasValue) o.Add('+csString(k)+', '+encode(v,'v.'+pascal(k)+'.Value')+');').join(' ');
    methods.push('private static JToken Write'+name+'('+name+' v) { var o=new JObject(); '+writes+' return o; }');
  } else if(s.type==='array')register(s.items,name+'Item',shared);
  else if(s.type==='union') {
    if(registeredNames.has(name))throw new Error('派生类型重名');registeredNames.add(name);s.csName=name;
    classes.push('public abstract class '+name+' { internal '+name+'() {} }');
    for(const b of s.branches){register(b,name+pascal(b.properties.kind.const),shared);const pos=classes.findIndex(c=>c.startsWith('public sealed class '+b.csName+' {'));classes[pos]=classes[pos].replace('class '+b.csName+' {','class '+b.csName+' : '+name+' {');}
    methods.push('private static '+name+' Read'+name+'(JToken t) { switch(t["kind"]!.Value<string>()) { '+s.branches.map(b=>'case '+csString(b.properties.kind.const)+': return Read'+b.csName+'(t);').join(' ')+' default: throw new InvalidOperationException("未知联合分支"); } }');
    methods.push('private static JToken Write'+name+'('+name+' v) { '+s.branches.map(b=>'if(v is '+b.csName+' x'+b.csName+') return Write'+b.csName+'(x'+b.csName+');').join(' ')+' throw new InvalidOperationException("未知联合分支"); }');
  }
}
function csType(s) {
  let t=s.type==='string'?'string':s.type==='integer'?'long':s.type==='number'?'double':s.type==='boolean'?'bool':s.type==='null'?'object':s.type==='array'?'List<'+csType(s.items)+'>':s.boundary?'JObject':s.csName;
  return t+(s.nullable||s.type==='null'?'?':'');
}
function decode(s,t,depth=0) {
  const inner=s.type==='string'?t+'.Value<string>()!':s.type==='integer'?'checked((long)ContractValidator.ReadNumber('+t+'))':s.type==='number'?'ContractValidator.ReadNumber('+t+')':s.type==='boolean'?t+'.Value<bool>()':s.type==='null'?'null':s.type==='array'?'((JArray)'+t+').Select(x'+depth+' => '+decode(s.items,'x'+depth,depth+1)+').ToList()':s.boundary?'(JObject)'+t+'.DeepClone()':'Read'+s.csName+'('+t+')';
  return s.nullable?'('+t+'.Type == JTokenType.Null ? ('+csType(s)+')null : '+inner+')':inner;
}
function encode(s,v,depth=0) {
  const inner=s.type==='null'?'JValue.CreateNull()':['string','integer','number','boolean'].includes(s.type)?'new JValue('+v+')':s.type==='array'?'new JArray('+v+'.Select(x'+depth+' => '+encode(s.items,'x'+depth,depth+1)+'))':s.boundary?v+'.DeepClone()':'Write'+s.csName+'('+v+')';
  return s.nullable?'('+v+' == null ? JValue.CreateNull() : '+inner+')':inner;
}
for(const e of entries)register(e.model,pascal(e.name),historyNames.has(e.name)||e.name==='journal-control'||e.name==='journal-control-v2'||e.name==='operation-journal-record-v3'||guidanceOutputs.has(e.name)||stopNames.has(e.name)||taskSubmissionNames.has(e.name)||saveSubmissionNames.has(e.name)||e.schema===goalQuery||e.schema===goalLookup||e.name==='module-runtime-page'||e.name==='zone-paint-query'||e===roadDefinitionQuery||e.name==='building-build-command'||e.name==='building-build-query'||e.model===buildingRelocationWriteQuery||e===buildingRelocationResult);
const modelsCs=[...managedHeader,...classes,'}',''].join('\n');
const codecCs=[...managedHeader,'public static class ContractCodec {',...methods];
for(const e of entries) {
  const name=pascal(e.name),type=csType(e.model);
  codecCs.push('public static '+type+' Decode'+name+'(JToken value, RegisteredBinding? binding = null) { ContractCatalog.Require(SchemaIds.'+name+', value, binding); return '+decode(e.model,'value')+'; }');
  codecCs.push('public static JToken Encode'+name+'('+type+' value, RegisteredBinding? binding = null) { var token='+encode(e.model,'value')+'; ContractCatalog.Require(SchemaIds.'+name+', token, binding); return token; }');
}
for(const part of ['Source','Record'])codecCs.push('public static History'+part+' DecodeHistory'+part+'(JToken value) { ContractCatalog.RequireHistory'+part+'(value); return ReadHistory'+part+'(value); }');
codecCs.push('}','}','');
const fixtureSchema=JSON.parse(fs.readFileSync(path.join(root,'contracts/fixtures/profile-schema.json'),'utf8'));
const fixtureMetadata=JSON.parse(fs.readFileSync(path.join(root,'contracts/fixtures/profile-metadata.json'),'utf8'));
const fixtureModel=compileSchema(fixtureSchema,fixtureMetadata);
const fixtureNodeCs=nodeCs(fixtureModel);
classes.length=0;methods.length=0;registeredNames.clear();register(fixtureModel,'ProfileFixture');
const fixtureCs=['// <auto-generated/>','#nullable enable','using System;','using System.Collections.Generic;','using System.Linq;','using Newtonsoft.Json.Linq;','using SkylinesLink.Contracts;','namespace SkylinesLink.Contracts.Fixtures {',
'public static class FixtureCatalog {',
'private static readonly IReadOnlyDictionary<string,SchemaNode> Models = new Dictionary<string,SchemaNode> { { '+csString(fixtureSchema.$id)+', '+fixtureNodeCs+' } };',
'private static readonly Func<string,JToken?> ReadSchema = id => id == '+csString(fixtureSchema.$id)+' ? JToken.Parse('+csString(q(fixtureSchema))+') : null;',
'public static ValidationResult Validate(string id,JToken value) => ContractValidator.Validate(id,value,null,Models,ReadSchema,Array.Empty<CapabilityDeclaration>());',
'public static void Require(JToken value) { var r=Validate('+csString(fixtureSchema.$id)+',value);if(!r.Valid)throw new ContractValidationException(r.Issues); }',
'}',...classes,'public static class FixtureCodec {',...methods,
'public static ProfileFixture Decode(JToken value) { FixtureCatalog.Require(value); return ReadProfileFixture(value); }',
'public static JToken Encode(ProfileFixture value) { var token=WriteProfileFixture(value);FixtureCatalog.Require(token);return token; }','}','}',''].join('\n');

const syntaxTemplate=fs.readFileSync(path.join(root,'tools/contracts/StrictJsonSyntax.cs.template'),'utf8');
const outputs=new Map([
  ['tools/build/ProductVersion.generated.props','<!-- <auto-generated/> package.json is the product version authority. -->\n<Project><PropertyGroup><Version>'+productVersion+'</Version></PropertyGroup></Project>\n'],
  ['src/host/src/shared/product-version.generated.ts','// <auto-generated/> Derived from the root package.json.\nexport const productVersion = '+JSON.stringify(productVersion)+';\n'],
  ['tests/integration/runtime/ProductVersion.generated.cs','// <auto-generated/> Derived from the root package.json.\nnamespace SkylinesLink.RuntimeProbe\n{\n    internal static class RuntimeProductVersion\n    {\n        internal const string Value = '+csString(productVersion)+';\n    }\n}\n'],
  ['tests/contracts/FixtureContracts.generated.cs',fixtureCs],
  ['contracts/cs/SkylinesLink.Contracts/StrictJsonSyntax.generated.cs',syntaxTemplate.replace('__NAMESPACE__','SkylinesLink.Contracts')],
  ['src/desktop/SkylinesLink.Deployment/Generated/StrictJsonSyntax.generated.cs',syntaxTemplate.replace('__NAMESPACE__','SkylinesLink.Deployment.Generated')],
  ['src/desktop/SkylinesLink.Deployment/Generated/DeploymentContracts.generated.cs',generateDeployment(entries,sharedTypes,historyLimitsCs)],
  ['contracts/ts/private-history-limits.generated.ts','// <auto-generated/>\nexport const privateHistoryLimits = Object.freeze('+JSON.stringify(historyLimits)+' as const);\n'],
  ['contracts/ts/index.ts',ts],
  ['contracts/ts/schema-documents.generated.ts',tsSchemaDocuments],
  ['contracts/ts/validation-models.generated.ts',tsValidationModels],
  ['contracts/cs/SkylinesLink.Contracts/ControlTransportProfile.generated.cs',controlProfileCs],
  ['contracts/cs/SkylinesLink.Contracts/ContractCatalog.generated.cs',catalogCs],
  ['contracts/cs/SkylinesLink.Contracts/ContractModels.generated.cs',modelsCs],
  ['contracts/cs/SkylinesLink.Contracts/ContractCodec.generated.cs',codecCs.join('\n')],
  ['contracts/schema-identities.generated.json',JSON.stringify(identities.documents,null,2)+'\n'],
  ['contracts/semantic-identities.generated.json',JSON.stringify(identities.semantics,null,2)+'\n']
]);
let stale=false;
for(const [relative,content] of outputs) {
  const target=path.join(root,relative);
  if(check){if(!fs.existsSync(target)||fs.readFileSync(target,'utf8')!==content){console.error('派生产物不一致：'+relative);stale=true;}}
  else { fs.mkdirSync(path.dirname(target),{recursive:true}); fs.writeFileSync(target,content,'utf8'); }
}
if(stale)process.exitCode=1;
else console.log((check?'契约派生检查通过':'契约生成完成')+'：'+entries.length+' schemas / '+declarations.length+' capabilities');
