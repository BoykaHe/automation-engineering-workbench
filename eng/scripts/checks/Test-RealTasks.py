"""Read-only V21/V20 release rehearsal. No transport, execution, replay or ledger update."""
import argparse
from collections import Counter, defaultdict
from datetime import datetime
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mcp_results import envelope
from release_tool_families import release_version, release_version_self_test

MANIFEST = Path(__file__).resolve().parents[3] / 'manifest'
RELEASES = ('21', '20')
# + preview then apply, ! direct effect, - preview then intentional refusal. Other calls are reads.
TASKS = {
    'S01': ('只读自检，核对安装、权限和完整注册表', 'GetEnvironmentDiagnostics RunCapabilitySelfTest ListPortalProcessProjects'),
    'S02': ('隔离新建，核对专用进程和空目录', '!ConnectIsolatedPortal GetSessionState +CreateProject GetSessionState +SaveProject'),
    'H01': ('从同一目录行选 PLC、Classic、Unified，核对树', 'SearchHardwareCatalog +CreateHardwareDevice '
            'SearchHardwareCatalog +CreateHardwareCatalogDevice SearchHardwareCatalog +CreateHardwareCatalogDevice GetProjectTree'),
    'H02': ('核对同一接口和子网', '+EnsureSubnet +AttachDeviceNodeToSubnet GetDeviceItemNetworkInfo'),
    'P01': ('变量表、Bool 和 Int 常量读回', 'ListPlcTagTables +CreatePlcTagTable +CreatePlcTag +CreatePlcUserConstant '
            'ListPlcTags ListPlcUserConstants +SaveProject'),
    'H03': ('输入输出地址对账和四个文件', 'GetDeviceAddressing +CreatePlcTag +CreatePlcTag ListPlcTags !AnalyzePlcIoList'),
    'P02': ('SCL 暂存、导入、生成、清理和编译', '+StageImportFiles +ImportPlcExternalSource +GenerateBlocksFromExternalSource '
            '+CleanupStagedImportFiles GetPlcBlockInfo +CompilePlcDiagnostics'),
    'P03': ('同一块 XML 往返、读回和编译', '+ExportPlcBlock +ImportPlcBlock GetPlcBlockInfo +CompilePlcSoftware'),
    'P04': ('核对变量表及每个导出项', 'GetProjectTree +CompilePlcSoftware ListPlcTagTables +ExportPlcTagTable +ExportPlcBlocks'),
    'P05': ('XLSX 单处修改往返和编译', '+ExportPlcTagTable +ConvertEngineeringTable +ConvertEngineeringTable '
            '+ImportPlcTagTable ListPlcTags +ExportPlcTagTable +CompilePlcSoftware'),
    'C01': ('Classic 同分辨率画面生成、导入和编译', 'BuildClassicHmiScreen +ImportHmiScreen ListHmiScreens !CompileHmiDiagnostics'),
    'U01': ('Unified 符号绑定、按钮文本和事件读回', 'ListHmiTagTables +EnsureUnifiedHmiConnection +EnsureUnifiedHmiTag '
            'ListHmiTags +EnsureUnifiedHmiScreen +EnsureUnifiedHmiScreenItem +SetUnifiedMultilingualProperty GetUnifiedHmiTexts '
            '+EnsureUnifiedHmiButtonAction GetUnifiedHmiButtonEvent !CompileHmiDiagnostics'),
    'U02': ('设计语言读回及停用语言拒绝前后对照', '+ApplyUnifiedHmiScreenDesign GetUnifiedHmiTexts '
            '-ApplyUnifiedHmiScreenDesign GetUnifiedHmiTexts !CompileHmiDiagnostics'),
    'A01': ('工程概览与三个有序子结果', 'GetProjectInfo GetProjectTree RunReadOnlyToolBatch'),
    'V01': ('专用本地仓库，只提交本次导出', '+CompilePlcSoftware +ExportPlcBlocks ManagePlcGitRepository '
            'ManagePlcGitRepository +ManagePlcGitRepository ManagePlcGitRepository'),
    'V02': ('指定工作区，逐对象核对一致', '+CreateVersionControlWorkspace +ConnectProjectToWorkspace '
            '+SynchronizeVersionControlWorkspace GetVersionControlStatus ListVersionControlWorkspaces'),
    'M01': ('仅限批准仿真，下载、在线零差异和断开', 'ListPlcSimAdvancedInstances +ManagePlcSimAdvancedInstance '
            '+ManagePlcSimAdvancedInstance ListPlcSimAdvancedInstances ListTransferRoutes +CompilePlcSoftware +SaveProject '
            'CheckDownloadReadiness +DownloadPlc !ConnectOnlinePlc GetOnlineState CompareSoftwareToOnline !DisconnectOnlinePlc GetOnlineState'),
    'M02': ('仅限同一 Run 实例，写后读回和场景断言', 'ListPlcSimAdvancedInstances GetPlcSimAdvancedTags GetPlcSimAdvancedTags '
            '+WritePlcSimAdvancedTags GetPlcSimAdvancedTags +RunPlcSimAdvancedTestScenario'),
    'S04': ('保存、关闭、断开和退出核对', 'GetSessionState +SaveProject +CloseProject GetSessionState !DisconnectPortal ListPortalProcessProjects'),
    'S03': ('手动打开工程副本，只读绑定核对', 'ListPortalProcessProjects GetPortalConnectionReadiness !ConnectPortal !AttachOpenProject GetProjectTree'),
}
OBSERVATIONS = {'RunCapabilitySelfTest', 'GetSessionState', 'ListPortalProcessProjects', 'GetPortalConnectionReadiness',
                'GetVersionControlStatus', 'ListVersionControlWorkspaces', 'ListHmiTagTables', 'ListHmiTags', 'AnalyzePlcIoList'}
OWNER_ATTRIBUTES = ('PositionNumber', 'TypeIdentifier', 'OrderNumber', 'TypeName')
TYPES = {'integer': int, 'string': str, 'boolean': bool, 'array': list, 'object': dict}
BATCH = ['ListPlcBlocks', 'ListPlcTagTables', 'ListHmiScreens']


class Blocked(ValueError):
    """Only fixed diagnostics (never raw arguments or exception strings) may be shown."""


def require(ok, message):
    if not ok:
        raise Blocked(message)


def load(path):
    return json.loads(path.read_bytes())


WRITES = {t['name'] for t in load(MANIFEST / 'tools-list.json')['tools'] if t['operation'] in ('WRITE', 'ONLINE-WRITE')}
WRITES.update(('StageImportFiles', 'CleanupStagedImportFiles'))


def plan(only=None):
    for task, (_, sequence) in TASKS.items():
        if only and task not in only:
            continue
        for step in (sequence + ' GetSessionState').split():
            name = step.lstrip('+!-')
            if step.startswith(('+', '-')):
                yield task, name, 'preview'
            yield task, name, {'+': 'apply', '-': 'refuse', '!': 'effect'}.get(step[0], 'read')


def schemas(release):
    catalog = load(MANIFEST / 'contracts' / 'v4' / 'baseline' / (release + '.json'))
    require(catalog['release'] == release, 'wrong contract release')
    result = {tool['name']: tool['inputSchema'] for tool in catalog['tools']}
    require({step[1] for step in plan()} | set(BATCH) <= result.keys(), 'missing registered tool')
    for _, name, mode in plan():
        if mode == 'preview':
            require('dryRun' in result[name]['properties'], name + ' has no preview')
    return result


def arguments(schema, args):
    require(isinstance(args, dict) and set(schema.get('required', [])) <= args.keys() <= schema['properties'].keys(),
            'missing or unregistered argument')
    for key, value in args.items():
        kind = schema['properties'][key].get('type')
        require(kind in TYPES and type(value) is TYPES[kind], 'invalid argument type')


def valid_hash(value):
    return isinstance(value, str) and re.fullmatch('[a-fA-F0-9]{64}', value) is not None


def stamp(value):
    time = datetime.fromisoformat(value)
    require(time.tzinfo is not None, 'timestamp missing offset')
    return time


def checked(reply, release, name, mode):
    body = envelope(reply)
    meta, data = body['meta'], body['data']
    code = (body['error'] or {}).get('code')
    require(code != 'OUTCOME_UNKNOWN' and 'unknown' not in (meta['outcome'], meta['execution']),
            'OUTCOME_UNKNOWN: STOP, reconcile request and target, never replay')
    require(meta['releaseKey'] == release and meta['tool'] == name and isinstance(meta['requestId'], str)
            and meta['requestId'].strip(), 'wrong release, tool or request ID')
    require(not any(w['code'] in ('APPROVAL_DISABLED', 'UNSETTLED_CALLS') for w in meta['warnings']), 'unsafe session')
    if mode == 'refuse':
        require(not body['ok'] and code == 'NOT_FOUND' and meta['outcome'] == 'rejected-before-operation'
                and meta['execution'] == 'not-started' and meta['completeness'] == 'none', 'expected disabled culture refusal')
        return meta, {}
    effect = mode in ('apply', 'effect')
    require(not any(stage in ('unknown', 'failed', 'partial') for stage in (meta.get('stages') or {}).values()),
            'incomplete stage')
    require(body['ok'] and meta['outcome'] == 'succeeded' and meta['execution'] == ('completed' if effect else 'read-only'),
            'not a successful ' + mode)
    require(isinstance(data, dict) and data and (mode == 'read' or data.get('executed', effect) is effect)
            and data.get('dryRun', mode == 'preview') is (mode == 'preview')
            and not any(data.get(k) for k in ('applyBlocked', 'outcomeUnknown', 'truncated', 'incomplete')), 'missing or conflicting result')
    paging = meta['paging']
    more = paging and paging.get('nextOffset') is not None
    require(meta['completeness'] == 'complete' or (meta['completeness'] == 'partial'
            and (name in OBSERVATIONS or more)), 'incomplete result')
    require(not paging or more or paging['complete'] is True, 'incomplete paging')
    return meta, data


def complete_evidence(value):
    """Reject truncated=true and any dataComplete other than true at every depth of one result, for every task."""
    if isinstance(value, dict):
        require(value.get('truncated') is not True, 'truncated evidence')
        require(value.get('dataComplete', True) is True, 'incomplete evidence')
    for child in value.values() if isinstance(value, dict) else value if isinstance(value, list) else ():
        complete_evidence(child)


def utf16_length(text):
    return len(text.encode('utf-16-le', 'surrogatepass')) // 2


def reassembled(row, lines, release, catalog):
    """Return a step's full reply and the meta of its continuation pages.

    The host parks an oversized reply and returns its first characters. The rows after it must be every GetExportContent page of that
    one export, in order; the joined text must have the announced length and SHA-256 and be the reply the first page announced.
    """
    first = envelope(row['reply'])
    head = first['data']
    if not first['ok'] or not isinstance(head, dict) or 'continuation' not in head:
        return row['reply'], []
    export, follow = head['export'], head['continuation']
    require(follow['name'] == 'GetExportContent' and follow['arguments']['exportId'] == export['id'] and export['id']
            and export['tool'] == first['meta']['tool'] and valid_hash(export['sha256']), 'invalid continuation')
    text, body, pages, total = '', first, [], export['totalLength']
    while True:
        data, paging = body['data'], body['meta']['paging']
        start = utf16_length(text)
        require(data['export'] == export, 'continuation page of another export')
        require(paging['offset'] == start and paging['unit'] == 'utf16' and paging['total'] == total
                and data['text'] and data['returned'] == utf16_length(data['text']), 'continuation page missing or out of order')
        text += data['text']
        end = start + data['returned']
        require(paging['complete'] is (end == total) and paging['nextOffset'] == (None if end == total else end), 'continuation page gap')
        if end == total:
            break
        following = json.loads(next(lines, 'null'))
        require(following and following['task'] == row['task'], 'missing continuation page')
        args = following['arguments']
        arguments(catalog['GetExportContent'], args)
        body = envelope(following['reply'])
        meta = body['meta']
        require(args['exportId'] == export['id'] and args.get('offset', 0) == end, 'continuation request of another export or offset')
        require(body['ok'] and meta['tool'] == 'GetExportContent' and meta['releaseKey'] == release and meta['outcome'] == 'succeeded'
                and meta['execution'] == 'read-only' and 'continuation' not in body['data'], 'failed continuation page')
        pages.append(meta)
    # A page may end between the two halves of a surrogate pair.
    raw = text.encode('utf-16-le', 'surrogatepass').decode('utf-16-le').encode('utf-8')
    require(len(raw) == export['byteLength'] and hashlib.sha256(raw).hexdigest() == export['sha256'].lower(), 'continuation hash mismatch')
    full = envelope(json.loads(raw))
    require(all(full['meta'].get(key) == first['meta'].get(key) for key in (
        'tool', 'releaseKey', 'requestId', 'timestamp', 'outcome', 'execution', 'completeness', 'warnings')), 'continuation of another reply')
    return full, pages


def below(path, root):
    child, parent = PureWindowsPath(path), PureWindowsPath(root)
    require(child.is_absolute() and re.fullmatch('[A-Za-z]:', child.drive) and '..' not in child.parts
            and parent in child.parents, 'path outside dedicated directory')
    return child


def session(task, data, state):
    snapshot = data['sessionState']
    require(data['releaseKey'] == state['release'] and snapshot['switches']['approval']['enabled'] is True
            and snapshot['unsettled'] == [] and not snapshot.get('workerFault'), 'unsettled, faulted or approval disabled')
    if task == 'S01':
        state['root'] = below(PureWindowsPath(data['outputRoot']) / state['runId'], data['outputRoot'])
    require(state['root'].parent == PureWindowsPath(data['outputRoot']), 'output root changed')
    if task == 'S01' or state.get('disconnected'):
        require(snapshot['connected'] is False and data['isAttached'] is False and snapshot['binding'] is None
                and data['projectFile'] is None, 'unexpected binding')
        return
    identity = snapshot['binding']['identity']
    process = (identity['processId'], stamp(identity['processStartUtc']))
    require(identity['tiaMajorVersion'] == release_version(state['release'])[0] and process[0] == data['processId'] > 0
            and snapshot['connected'] is True and data['isAttached'] is True, 'process identity')
    if task == 'S02' and 'project' not in state:
        state['process'] = process
    require(process == state['process'] and data['projectFile'] == identity['projectPath'] == state.get('project'),
            'project or process changed')
    if state.get('project'):
        binding = (identity['generation'], snapshot['workerGeneration'])
        require(all(binding) and binding == state.setdefault('binding', binding), 'binding generation changed')
        require(data['ownsProject'] is (task != 'S03'), 'wrong ownership')


def binding_step(task, name, args, data, state):
    if name == 'GetEnvironmentDiagnostics':
        require(args['fix'] is False and data['ready'] is True, 'installation or permission not ready')
    elif name == 'GetSessionState':
        session(task, data, state)
    elif name == 'ConnectIsolatedPortal':
        require(data['evidence']['verified'] is True and data['evidence']['isolated'] is True, 'unverified isolation')
    elif name == 'ListPortalProcessProjects':
        require(data['releaseKey'] == state['release'], 'wrong process release')
        if task == 'S03':
            row, = data['processes']
            copy = below(row['projectPath'], state['root'])
            require(copy != PureWindowsPath(state['original']) and copy.suffix == '.ap' + state['release'], 'not a dedicated copy')
            state['process'] = (row['processId'], stamp(row['osStartTimeUtc']))
            require(state['process'] != state['isolated'], 'still isolated process')
            state['project'] = row['projectPath']
            state.pop('binding')
            state.pop('disconnected')
        else:
            require(data['processes'] == [], 'expected empty isolated environment')
    elif name in ('GetPortalConnectionReadiness', 'ConnectPortal'):
        require(args['processId'] == state['process'][0] and not args.get('takeOver'), 'wrong PID or takeover')
        if name == 'GetPortalConnectionReadiness':
            require(data['processFound'] is True and data['process']['projectPath'] == state['project']
                    and stamp(data['process']['osStartTimeUtc']) == state['process'][1], 'process changed')
    elif name == 'AttachOpenProject':
        require(args['projectName'] == PureWindowsPath(state['project']).stem and args['expectedProjectFile'] == state['project'], 'wrong copy name')
    elif name == 'CreateProject':
        path = below(data['projectFile'], state['root'])
        require(PureWindowsPath(args['directoryPath']) == state['root'] and path.stem == args['projectName']
                and path.suffix == '.ap' + state['release'], 'wrong new project')
        state['project'] = state['original'] = data['projectFile']
        state['isolated'] = state['process']
    elif name == 'SaveProject':
        require(data['executed'] is True and data['projectFile'] == state['project'], 'save not executed')
    elif name == 'CloseProject':
        require(data['executed'] is True and args['discardChanges'] is False and not args.get('secondaryProjectFile'), 'discard or secondary close')
        state['project'] = None
    elif name == 'DisconnectPortal':
        state['disconnected'] = True


def confirm(name, props, args, preview, state):
    before, data = preview
    expected = dict(before, dryRun=False)
    for key in ('confirm', 'confirmInstanceChange', 'confirmWrite', 'confirmRun'):
        if key in props:
            require(before.get(key, False) is False, 'preview confirmed')
            expected[key] = True
    if data.get('projectFile') and name != 'CreateProject':
        require(data['projectFile'] == state['project'], 'wrong preview project')
    if 'expectedProjectFile' in props:
        expected['expectedProjectFile'] = data['projectFile'] if name == 'CreateProject' else state['project']
    if name == 'CloseProject':
        require(data['isModified'] is False, 'save not confirmed')
    if 'expectedPlanHash' in props:
        proof = data['evidence'] if name in ('ImportPlcBlock', 'ImportPlcTagTable') else data
        require(valid_hash(proof['planHash']), 'missing plan hash')
        expected['expectedPlanHash'] = proof['planHash']
    if 'expectedInventoryHash' in props:
        require(valid_hash(data['inventoryHash']) and data['inventoryComplete'] is True, 'missing inventory')
        expected['expectedInventoryHash'] = data['inventoryHash']
    require(args == expected and args['dryRun'] is False, 'changed preview, target, confirmation or hash')


def batch(name, args, data, state, release):
    items = data['items']
    require(items and [row['index'] for row in items] == list(range(len(items))), 'empty or unordered batch')
    if name == 'RunReadOnlyToolBatch':
        require([op['name'] for op in args['operations']] == [row['target'] for row in items] == BATCH, 'batch targets')
        for op, row, target in zip(args['operations'], items, BATCH):
            require(op['arguments']['softwarePath'] == state['classic' if target == 'ListHmiScreens' else 'plc'], 'batch path')
            meta, result = checked(row['result'], release, target, 'read')
            require(not (meta['paging'] or {}).get('nextOffset') and result['items'], 'incomplete overview')
        return
    outputs = []
    for row in items:
        _, result = checked(row['result'], release, name, 'effect')
        output = below(result['outputFile'], args['exportDirectory'])
        require(result['status'] == 'exported' and output not in outputs, 'missing or repeated export')
        if args.get('stripVolatile'):
            require(result['volatileNormalized'] is True, 'unverified normalization')
        outputs.append(output)
    state['exports'] = outputs


def plc(task, name, args, data, state):
    if name == 'CreatePlcTagTable':
        require(args['plc'] == state['device'] and args['group'] == '', 'wrong table location')
        state['table'] = args['name']
        state['tags'] = {}
    if name in ('CreatePlcTag', 'CreatePlcUserConstant', 'ListPlcTags', 'ListPlcUserConstants'):
        require(args['plc'] == state['device'] and args['table'] == state['table'], 'wrong PLC table')
    if name == 'CreatePlcTag':
        require(args['dataType'] == 'Bool' and args['name'] not in state['tags'], 'tag declaration')
        state['tags'][args['name']] = args['address']
        if task == 'P01':
            require(args['address'] == '%M100.0', 'unexpected marker')
            state['marker'] = args['name']
    elif name == 'CreatePlcUserConstant':
        require(args['dataType'] == 'Int' and args['value'] == '5', 'constant arguments')
        state['constant'] = args['name']
    elif name in ('ListPlcTags', 'ListPlcUserConstants'):
        values = {r['name']: (r['dataType'], r['value']) for r in data['items']}
        expected = {tag: ('Bool', addr) for tag, addr in state['tags'].items()} if name == 'ListPlcTags' else {state['constant']: ('Int', '5')}
        require(expected.items() <= values.items(), 'tag or constant readback')
    elif name == 'StageImportFiles':
        source, = args['files']
        entry, = data['files']
        fixture = MANIFEST.parent / 'content/reference/tool-examples/languages/FC_Add.scl'
        require(source['fileName'] == 'FC_Add.scl' and source['kind'] == 'scl'
                and source['content'].replace('\r\n', '\n') == fixture.read_text(encoding='ascii'), 'unexpected SCL')
        content_hash = hashlib.sha256(source['content'].encode('ascii')).hexdigest()
        require(entry['sha256'].lower() == content_hash, 'staged content mismatch')
        state.update(staged=entry['path'], batch=data['batchId'], contentHash=content_hash)
    elif name == 'ImportPlcExternalSource':
        require(args['filePath'] == data['filePath'] == state['staged'] and data['sourceName'] in data['sourceNamesAfter']
                and data['inputSha256'].lower() == state['contentHash'], 'source mismatch')
        state['source'] = data['sourceName']
    elif name == 'GenerateBlocksFromExternalSource':
        require(args['externalSourceName'] == state['source'] and any(row['name'] == 'FC_Add' for row in data['generatedObjects']),
                'no generated block')
    elif name == 'CleanupStagedImportFiles':
        require(args['batchId'] == state['batch'] and data['deleted'] is True and not data.get('folderRetained'), 'staging not cleaned')
    elif name in ('CompilePlcDiagnostics', 'CompilePlcSoftware', 'CompileHmiDiagnostics'):
        require(data['state'] == 'Success' and data['errorCount'] == 0 and not data.get('errors')
                and not data.get('visibleErrorNodeCount') and not data.get('incomplete'), 'compile not clean')

def artifacts(task, name, args, data, state):
    if name == 'GetProjectTree':
        tree = data['value']
        require(isinstance(tree, str) and tree.strip(), 'empty project tree')
        if task == 'H01':
            require(len(set(state['devices'])) == 3 and all('Device: ' + device in tree for device in state['devices']), 'missing device in tree')
            state['tree'] = tree
    elif name == 'GetProjectInfo':
        project, = data['items']
        require(project['meta']['projectFile'] == state['project'], 'project overview mismatch')
    elif name == 'ListPlcTagTables':
        require(isinstance(data['items'], list) and (task != 'P04' or state['table'] in data['items']), 'missing table')
    elif name == 'SearchHardwareCatalog':
        state['catalog'] = data['items']
    elif name in ('CreateHardwareDevice', 'CreateHardwareCatalogDevice'):
        key = 'OrderNumber:' + data['articleNumber'] + '/' + data['version']
        require(data['status'] == 'created-verified' and data['executed'] is True and data['attempted'] is True
                and data['deviceName'] == args['deviceName'] and data['typeIdentifier'] == key and data['processId'] == state['process'][0]
                and any(item['typeIdentifier'] == key for item in state['catalog']), 'unverified catalog selection')
        if name == 'CreateHardwareDevice':
            require((data['articleNumber'], data['version']) == (args['preferredMlfb'], args['preferredVersion']), 'PLC model')
            state['device'] = data['deviceName']
        else:
            require(args['keyword'] == key, 'panel model')
        state.setdefault('devices', []).append(data['deviceName'])
    elif name == 'EnsureSubnet':
        require(data['subnetType'] == args['subnetType'] == 'PROFINET' and data['subnetName'] == args['subnetName']
                and data['anchorDeviceItemPath'] == args['anchorDeviceItemPath'], 'unexpected subnet')
        state['subnet'] = args['subnetName']
    elif name == 'AttachDeviceNodeToSubnet':
        index = args['interfaceIndex']
        require(data['subnetName'] == args['subnetName'] == state['subnet'] and data['deviceItemPath'] == args['deviceItemPath']
                and data['interfaceIndex'] == index and index in range(len(data['candidateNodes']))
                and data['candidateNodes'][index] == data['selectedNodeBefore']
                and any(row.endswith('; connectedSubnet=' + state['subnet']) for row in data['readback']), 'subnet mismatch')
        state['interface'] = args['deviceItemPath']
    elif name == 'GetDeviceItemNetworkInfo':
        require(args['deviceItemPath'] == state['interface'] and data['attributes']
                and data['deviceItemName'] == args['deviceItemPath'].split('/')[-1], 'no network readback')
    elif name == 'GetDeviceAddressing':
        evidence = data['evidence']
        rows = evidence['registeredAddresses']
        require(evidence['isAddressController'] is True and rows and evidence['dataComplete'] is True, 'incomplete hardware addresses')
        for row in rows:
            # Maintainer approval 2026-12-15: an attribute TIA itself declares unsupported is not missing. Any other unread one is.
            unread, unsupported = row['ownerNotRead'], row.get('ownerUnsupported', [])
            require(set(unread) <= set(unsupported), 'incomplete hardware address owners')
            require(set(unsupported) <= set(unread) <= set(OWNER_ATTRIBUTES) and len(set(unread)) == len(unread)
                    and len(set(unsupported)) == len(unsupported)
                    and all(row['owner' + attribute] is None for attribute in unread), 'inconsistent hardware address owners')
        require(all(failure.get('unsupported') is True for row in rows + evidence['records'] for failure in row['attributes']['failures']),
                'unread hardware address attributes')
        state['controller'] = args['devicePath'], args['itemPath']
    elif name == 'AnalyzePlcIoList':
        require(set(data['files']) == {'io-list.xlsx', 'address-conflicts.csv', 'tags-without-hardware.csv', 'hardware-without-tags.csv'}
                and all(below(path, data['exportDirectory']).name == file for file, path in data['files'].items()), 'missing IO output')
        require(data['rows'] and data['rowsTruncated'] is False and data['notRead'] == [] and data['counts']['notRead'] == 0
                and data['counts']['alignedTags'] >= 2 and (args['devicePath'], args['itemPath']) == state['controller'] and {a[:2] for a in state['tags'].values()} >= {'%I', '%Q'}, 'incomplete IO')
    elif name in ('ExportPlcBlock', 'ExportPlcTagTable'):
        below(data['outputFile'], state['root'])
        if name == 'ExportPlcBlock':
            require(args['blockPath'] == 'Main', 'wrong exported block')
        else:
            require(args['tagTableName'] == state['table'] and args['exportFile'] == data['outputFile'], 'wrong export table')
        state['xml'] = data['outputFile']
    elif name in ('ImportPlcBlock', 'ImportPlcTagTable'):
        target = 'Main' if task == 'P03' else state['table']
        require(args['importPath'] == state['xml'] and args['overwrite'] is True and target in data['affectedNames'], 'wrong import')
    elif name == 'ConvertEngineeringTable':
        require(args['kind'] == 'plcTagTable' and args['format'] == 'xlsx', 'wrong spreadsheet format')
        to_table = 'xlsx' not in state
        require(args['direction'] == ('toTable' if to_table else 'fromTable') and
                (args['inputPath'] == state['xml'] if to_table else args['templatePath'] == state['xml'] and args['inputPath'] == state['xlsx']),
                'spreadsheet chain')
        require(data['exportFile'] == args['exportFile'], 'conversion output')
        if not to_table:
            changes = data['changes']
            require(changes['updated'] == 1 and changes['added'] == 0 and changes['unchanged'] > 0, 'wrong Excel delta')
        state['xlsx' if to_table else 'xml'] = args['exportFile']
    elif name == 'GetPlcBlockInfo':
        require(data['name'] == args['blockPath'] == ('FC_Add' if task == 'P02' else 'Main'), 'block readback')
    else:
        raise Blocked('missing tool-specific check')


def hmi(task, name, mode, args, data, state):
    if name == 'BuildClassicHmiScreen':
        screen = args['design']['screen']
        require(screen['width'] > 0 and screen['height'] > 0 and screen['name'] in data['xml'], 'missing Classic screen XML')
        state['screen'] = screen['name']
    elif name == 'ImportHmiScreen':
        require(args['folderPath'] == '' and not args.get('overwrite'), 'expected a fresh screen')
    elif name == 'ListHmiScreens':
        require(state['screen'] in data['items'], 'missing Classic screen')
    elif name == 'ListHmiTagTables':
        require(data['items'], 'no Unified table')
        state['tables'] = data['items']
    elif name == 'EnsureUnifiedHmiConnection':
        require(args['plcName'] == state['device'] and args['connectionName'], 'connection target')
        state['connection'] = args['connectionName']
    elif name == 'EnsureUnifiedHmiTag':
        require(args['plcName'] == state['device'] and args['plcTag'] == state['marker'] and args['connectionName'] == state['connection']
                and args['tagTableName'] in state['tables'] and data['evidence']['bindingStatus'] == 'SymbolicVerified'
                and data['evidence']['bindingVerified'] is True and args.get('requireVerifiedBinding', True) is True, 'tag not verified')
        state.update(hmiTag=args['tagName'], tagTable=args['tagTableName'])
    elif name == 'ListHmiTags':
        require(args['tagTableName'] == state['tagTable'] and state['hmiTag'] in data['items'], 'missing HMI tag')
    elif name == 'EnsureUnifiedHmiScreen':
        state['unifiedScreen'] = args['screenName']
    elif name == 'EnsureUnifiedHmiScreenItem':
        require(args['itemType'] == 'Button' and not args.get('text'), 'button must precede text')
        state['button'] = args['itemName']
    elif name == 'SetUnifiedMultilingualProperty':
        screen, item = args['objectPath']
        require(screen == {'property': 'Screens', 'name': state['unifiedScreen'].lstrip('/')}
                and item == {'property': 'ScreenItems', 'name': state['button']} and args['property'] == 'Text'
                and args['culture'] == 'en-US' and args['rawText'], 'wrong button text target')
        state.update(item=state['button'], text=args['rawText'])
    elif name == 'ApplyUnifiedHmiScreenDesign':
        item, = args['design']['items']
        require(item['type'] == 'Text' and args['strict'] is True and item['culture'] == ('zh-CN' if mode == 'refuse' else 'en-US'), 'culture or strict')
        if mode == 'refuse':
            require(item['name'] == state['item'] and item['text'] != state['text'], 'ineffective negative control')
        else:
            state.update(item=item['name'], text=item['text'])
    elif name == 'GetUnifiedHmiTexts':
        require(args['itemName'] == state['item'] and data['evidence']['languages'] == [{'culture': 'en-US', 'text': state['text']}],
                'text readback')
    elif name == 'EnsureUnifiedHmiButtonAction':
        require(args['buttonName'] == state['button'] and args['targetTag'] == state['hmiTag'] and args['eventType'] == 'Down'
                and args['actionKind'] == 'set-bit' and not args.get('syntaxCheck'), 'button action')
    elif name == 'GetUnifiedHmiButtonEvent':
        require(args['buttonName'] == state['button'] and args['eventType'] == 'Down'
                and args['screenPath'] == state['unifiedScreen'] and state['hmiTag'] in data['event']['ScriptCode'], 'button readback')
    if 'screenName' in args:
        require(args['screenName'] == state['unifiedScreen'], 'wrong Unified screen')


# Evidence fields that every V20/V21 (OPENNESS_VCI_MODERN) reply carries; a missing one blocks and never counts as zero.
# V16-V19 lack several of them, but RT runs V20/V21 only. Connect always writes formatEvidence and formatEvidenceTruncated there,
# because the walk records the project node first. filesWritten, writtenFilesAfterFailure, notAttempted and skippedDisconnected
# appear only when nonzero, so their absence means none.
WORKSPACE_FIELDS = {
    'GetVersionControlStatus': ('success', 'workspaceName', 'rootPath', 'total', 'differing', 'unknown', 'dataComplete',
                                'unverifiedEqual', 'objects', 'unmappedFiles'),
    'ConnectProjectToWorkspace': ('success', 'workspaceName', 'rootPath', 'dryRun', 'visited', 'mapped', 'alreadyMapped', 'unsupported',
                                  'failed', 'truncated', 'mappedAfterFailure', 'unconfirmed', 'mayHaveChanged', 'writeOutcomeUnknown',
                                  'formatEvidence', 'formatEvidenceTruncated'),
    'SynchronizeVersionControlWorkspace': ('success', 'workspaceName', 'rootPath', 'dryRun', 'synchronized', 'failed', 'skippedEqual',
                                           'unverifiedEqual', 'skippedUnknown', 'dataComplete', 'notVerified', 'unconfirmed',
                                           'mayHaveChanged', 'writeOutcomeUnknown'),
}


def workspace(name, mode, args, data, state):
    """RT-V02 evidence: observationReviewed never overrides these contradictions."""
    evidence = data['evidence']
    missing = [key for key in WORKSPACE_FIELDS[name] if key not in evidence]
    require(not missing, 'missing workspace evidence: ' + ' '.join(missing))
    require(evidence['workspaceName'] == state['workspace'] and PureWindowsPath(evidence['rootPath']) == state['folder'],
            'workspace name or folder differs from the created one')
    require(not any(evidence.get(key) for key in ('truncated', 'formatEvidenceTruncated', 'notAttempted')), 'truncated workspace evidence')
    require(evidence.get('dataComplete', True) is True, 'incomplete workspace evidence')
    if name == 'GetVersionControlStatus':
        rows = evidence['objects']
        require(evidence['success'] is True and evidence['unverifiedEqual'] == 0 and evidence['unknown'] == evidence['differing'] == 0,
                'unverified or incomplete workspace status')
        require(evidence['unmappedFiles'] is not None, 'unmapped-file scan failed')
        require(evidence['unmappedFiles'] == [], 'workspace files without a mapping')
        require(rows and len(rows) == evidence['total'] == len(data['items'])
                and all(r['compareState'] == 'Equal' and r.get('verified', True) is True and r['error'] is None for r in rows)
                and all(' | Equal | ' in line for line in data['items']), 'workspace not equal')
        require(evidence['total'] == state['walk'], 'mapped count differs from the walk')
        state['mapped'] = len(rows)
        return
    connect = name == 'ConnectProjectToWorkspace'
    counts = ('failed', 'unconfirmed') + (('unsupported', 'mappedAfterFailure') if connect else
                                          ('notVerified', 'unverifiedEqual', 'skippedUnknown', 'skippedDisconnected'))
    require(evidence['success'] is True and all(evidence.get(key, 0) == 0 for key in counts) and evidence['writeOutcomeUnknown'] is False
            and evidence.get('writtenFilesAfterFailure', []) == [] and evidence.get('writtenFilesAfterFailureTotal', 0) == 0,
            'failed, unconfirmed or unverified workspace write')
    if mode == 'preview':
        require(evidence['dryRun'] is True and evidence['mayHaveChanged'] is False, 'workspace preview changed something')
        state['preview'] = evidence
        return
    before = state.pop('preview')
    require(evidence['dryRun'] is False, 'workspace apply ran as preview')
    if connect:
        require(all(evidence[key] == before[key] for key in ('visited', 'mapped', 'alreadyMapped', 'unsupported')),
                'connect differs from its preview')
        state['walk'] = evidence['mapped'] + evidence['alreadyMapped']
    else:
        # wouldSynchronize is reported only when the preview selected objects.
        require(evidence['synchronized'] == before.get('wouldSynchronize', 0) and evidence['skippedEqual'] == before['skippedEqual'],
                'synchronization differs from its preview')


def version_control(name, mode, args, data, state):
    if name == 'ManagePlcGitRepository':
        action = state['git'].pop(0)
        repo = args['repositoryPath']
        expected = {below(file, repo).relative_to(repo) for file in state['exports']}
        require(args['action'] == action and args['dryRun'] is False and repo == state.setdefault('repo', repo)
                and {PureWindowsPath(f) for f in args['files']} == expected and data['exitCode'] == 0, 'wrong Git action or files')
        if action == 'status' and not state['git']:
            require(not data['stdout'].strip(), 'repository not clean')
        if action == 'commit':
            require(args['message'].strip() and data['executed'] is True, 'no local commit')
    elif name == 'CreateVersionControlWorkspace':
        require(args['workspaceName'].strip(), 'empty workspace')
        state['workspace'] = args['workspaceName']
        state['folder'] = PureWindowsPath(args['folderPath'])
    elif name == 'ListVersionControlWorkspaces':
        require(any(r['name'] == state['workspace'] and r['mappedObjectCount'] == state['mapped']
                    and PureWindowsPath(r['rootPath']) == state['folder'] for r in data['evidence']['workspaces']),
                'missing workspace')
    else:
        require(args['workspaceName'] == state['workspace'] and not args.get('changedOnly'), 'wrong workspace or filtered status')
        if name == 'SynchronizeVersionControlWorkspace':
            require(args['changedOnly'] is False and args['direction'] == 'ProjectToWorkspace', 'wrong sync direction')
        if name == 'GetVersionControlStatus':
            rows = data['evidence']['objects']
            state['mapped'] = len(rows)
            require(args['changedOnly'] is False and rows and all(r['compareState'] == 'Equal' for r in rows), 'workspace not equal')
        workspace(name, mode, args, data, state)

def simulation(task, name, args, data, state):
    if name == 'ListPlcSimAdvancedInstances':
        require(args['includeState'] is True, 'simulation state required')
        if 'instance' not in state:
            require(data['instances'] == [], 'need a clean simulation environment')
            return
        instance, = data['instances']
        require(instance['name'] == state['instance'] and not instance.get('stateError') and instance['controllerIP'], 'wrong simulator')
        if task == 'M01':
            state['addresses'] = instance['controllerIP']
            state['instanceId'] = instance['id']
        else:
            require(state['instanceId'] == instance['id'] and state['ip'] in instance['controllerIP']
                    and instance['operatingState'] == 'Run', 'instance not in Run')
    elif name == 'ManagePlcSimAdvancedInstance':
        require(args['action'] == ('powerOn' if 'instance' in state else 'register') and args['communicationInterface'] == 'TCPIP',
                'unexpected simulator action')
        state.setdefault('instance', args['instanceName'])
    elif name == 'ListTransferRoutes':
        state['routes'] = {route['name'] for group in data['modes'] for route in group['pcInterfaces']
                           if route['name'] in ('PLCSIM Virtual Ethernet Adapter', 'Siemens PLCSIM Virtual Ethernet Adapter')}
        require(state['routes'], 'simulator route not listed')
    elif name == 'CheckDownloadReadiness':
        require(data['ready'] is True and not data.get('issues'), 'not ready')
    elif name == 'DownloadPlc':
        require(args['targetIpAddress'] in state['addresses'] and args['pgPcInterface'] in state['routes']
                and not args.get('confirmPhysicalTarget') and not any(v for k, v in args.items() if k.startswith('allow'))
                and args['trustDeviceCertificate'] is False and data['state'] in ('Success', 'Warning') and data['errorCount'] == 0,
                'unverified simulator download')
        state.update(ip=args['targetIpAddress'], adapter=args['pgPcInterface'])
    elif name == 'ConnectOnlinePlc':
        require(args['ipAddress'] == state['ip'] and args['pgPcInterface'] == state['adapter'] and args['trustDeviceCertificate'] is False,
                'wrong online target')
    elif name == 'GetOnlineState':
        online = not state.get('compared')
        require(data['isOnline'] is online and data['state'] == ('Online' if online else 'Offline'), 'unexpected online state')
    elif name == 'CompareSoftwareToOnline':
        require(data['isOnline'] is True and data['entries'] == [] and data['truncated'] is False, 'online differences')
        state['compared'] = True
    elif name == 'GetPlcSimAdvancedTags':
        require(data['items'] and data['state'] == 'Run' and not any(row.get('error') for row in data['items']), 'simulation tag errors')
        names = {row['name'] for row in data['items']}
        if 'tags' not in state:
            require(args['names'] == [], 'need simulation inventory')
            state['tags'] = names
        else:
            tag, = data['items']
            require(args['names'] == [tag['name']] and tag['name'] in state['tags']
                    and tag['name'] == state.setdefault('testTag', tag['name']) and tag['value'] is ('written' in state), 'tag readback')
    elif name == 'WritePlcSimAdvancedTags':
        require(args['values'] == [{'name': state['testTag'], 'value': True}] and args['values'][0]['value'] is True
                and data['executed'] is True, 'unexpected write')
        state['written'] = True
    elif name == 'RunPlcSimAdvancedTestScenario':
        scenario = args['scenario']
        write, wait, check, number = scenario['steps']
        require(scenario['instance'] == state['instance'] and scenario['mode'] == 'default' and write == {'write': {state['testTag']: True}}
                and set(scenario) == {'instance', 'mode', 'steps'} and set(check) == set(number) == {'assert'}
                and wait == {'waitMs': 300} and list(check['assert'].values()) == [True] and list(number['assert'].values()) == ['16#FF']
                and check['assert'].keys() | number['assert'].keys() <= state['tags'], 'unreviewed scenario')
        require(data['executed'] is True and data['executedSteps'] == len(data['steps']) == 4 and data['assertionsPassed'] == 2
                and data['failedSteps'] == 0 and all(step['ok'] is True for step in data['steps']), 'failed scenario')
    if 'instanceName' in args:
        require(args['instanceName'] == state['instance'], 'instance changed')


def observe(task, name, mode, args, data, state):
    for key in ('exportFile', 'exportDirectory', 'repositoryPath', 'folderPath', 'importPath'):
        if args.get(key) and not (key == 'folderPath' and name.startswith('Import')):
            below(args[key], state['root'])
    if data.get('projectFile') and name != 'CreateProject' and state.get('project'):
        require(data['projectFile'] == state['project'], 'project changed')
    if 'softwarePath' in args or 'hmiSoftwarePath' in args:
        role = 'classic' if task == 'C01' else 'unified' if task.startswith('U') else 'plc'
        path = args.get('softwarePath') or args['hmiSoftwarePath']
        require(path and '[softwarePath=' + path + ']' in state['tree'] and path == state.setdefault(role, path), 'software path changed')
        if role == 'unified':
            require(path != state['classic'], 'Classic and Unified paths coincide')
    if name in ('ExportPlcBlocks', 'RunReadOnlyToolBatch'):
        if task == 'V01':
            require(args['stripVolatile'] is True, 'normalization required')
        batch(name, args, data, state, state['release'])
    elif name in ('GetSessionState', 'SaveProject') or task.startswith('S') and name != 'GetProjectTree':
        binding_step(task, name, args, data, state)
    elif name.startswith(('Compile', 'CreatePlc')) or name in (
            'ListPlcTags', 'ListPlcUserConstants', 'StageImportFiles', 'ImportPlcExternalSource',
            'GenerateBlocksFromExternalSource', 'CleanupStagedImportFiles'):
        plc(task, name, args, data, state)
    elif task.startswith(('U', 'C')):
        hmi(task, name, mode, args, data, state)
    elif name == 'ManagePlcGitRepository' or task == 'V02':
        version_control(name, mode, args, data, state)
    elif task.startswith('M'):
        simulation(task, name, args, data, state)
    else:
        artifacts(task, name, args, data, state)


def check_approval(mode, name, row):
    if mode == 'apply' and name in WRITES:
        require(row.get('approval') == 'approved', 'missing Workbench approval review')


def confirm_target(data):
    require(data['targetKind'] == 'plcsim' and data['requiresPhysicalConfirmation'] is False, 'STOP: physical or unknown')


def records(lines, release, catalog, seen, progress=None, only=None):
    previous = None
    for task, name, mode in plan(only):
        offset, roster, items = 0, [], []
        while True:
            if progress is not None:
                progress['step'] = f'V{release} RT-{task} {name} {mode} offset={offset}'
            row = json.loads(next(lines, 'null'))
            require(row and row['task'] == 'RT-' + task, 'missing or unordered task')
            reply, pages = reassembled(row, lines, release, catalog)
            meta, data = checked(reply, release, name, mode)
            args = row['arguments']
            arguments(catalog[name], args)
            for identity in [meta, *pages]:
                request = identity['requestId']
                time = stamp(identity['timestamp'])
                require(request not in seen and (previous is None or time >= previous), 'reused or unordered evidence')
                seen.add(request)
                previous = time
            request = meta['requestId']
            check_approval(mode, name, row)
            if meta['completeness'] == 'partial' and name in OBSERVATIONS:
                require(row.get('observationReviewed') is True, 'missing limited observation review')
            paging = meta['paging'] or {}
            params = {k: v for k, v in args.items() if k != 'offset'}
            if offset == 0:
                first = params
            require(args.get('offset', 0) == paging.get('offset', 0) == offset and first == params, 'page gap or changed request')
            if name == 'RunCapabilitySelfTest':
                require(data['checks']['passed'] is True and data['selectedRelease']['key'] == release and
                        not any(args.get(k) for k in ('connectIfNeeded', 'includeProjectTree', 'inspectPortalProcesses')), 'unsafe self-test')
                roster.extend(tool['name'] for tool in data['registeredTools'])
            if name == 'SearchHardwareCatalog':
                items.extend(data['items'])
            if paging.get('nextOffset') is None:
                break
            # A page with a successor may say so in its own meta.truncated; any other flag on it is a gap the last page would not show.
            own = data.get('meta')
            complete_evidence(dict(data, meta={k: v for k, v in own.items() if k != 'truncated'}) if isinstance(own, dict) else data)
            require(name in ('RunCapabilitySelfTest', 'SearchHardwareCatalog') and paging['nextOffset'] > offset,
                    'unsupported or stalled pagination')
            offset = paging['nextOffset']
        if name == 'RunCapabilitySelfTest':
            require(set(roster) == catalog.keys() and len(roster) == data['registeredToolCount'] == len(catalog), 'incomplete roster')
        if name == 'SearchHardwareCatalog':
            data = dict(data, items=items)
        yield task, name, mode, args, data, request
    require(next(lines, None) is None, 'extra evidence')


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def candidate_identity(candidate, archive):
    c = load(candidate)
    require(re.fullmatch(r'\d+\.\d+\.\d+(?:-(?:beta|rc)\.\d+)?', c['version']) and re.fullmatch('[0-9a-f]{40}', c['commit']),
            'candidate version or commit')
    require(PureWindowsPath(c['zip']).name == archive.name and archive.suffix == '.zip' and c['zipSize'] == archive.stat().st_size > 0
            and digest(archive) == c['zipSha256'] and archive.with_suffix('.sha256').read_text(encoding='utf-8-sig').strip()
            == c['zipSha256'] + '  ' + archive.name, 'candidate ZIP mismatch')
    return {'package': c['version'], 'commit': c['commit'], 'zipSha256': c['zipSha256']}


def validate_run(run, release, version, expected, seen):
    require(expected.items() <= run.items() and run['release'] == release and run['tiaVersion'] == version
            and re.fullmatch(release + r'\.0(?:\.\d+){0,2}', version), 'wrong candidate or TIA installation')
    require(re.fullmatch('[a-zA-Z0-9_-]+', run['runId']) and run['isolated'] is True, 'not a dedicated session')
    require(run['date'] and run['runId'] not in seen, 'missing date or reused run')
    seen.add(run['runId'])


def verify(root, release, version, expected, seen, progress=None, only=None, start=None):
    # only/start let the self-test drive one task through this path with the state earlier tasks would leave.
    folder = root / ('V' + release)
    run = load(folder / 'run.json')
    validate_run(run, release, version, expected, seen)
    state = dict(start or {}, release=release, runId=run['runId'], git=['status', 'diff', 'commit', 'status'])
    catalog = schemas(release)
    previous = None
    with (folder / 'calls.jsonl').open(encoding='utf-8-sig') as calls:
        for task, name, mode, args, data, request in records(calls, release, catalog, seen, progress, only):
            if previous != task:
                review = run['reviews']['RT-' + task]
                note = folder / ('RT-' + task + '.md')
                require(review['status'] == 'verified' and digest(note) == review['sha256'] and review['sha256'] not in seen,
                        'manual review missing or reused')
                seen.add(review['sha256'])
                text = note.read_text(encoding='utf-8-sig')
                require(expected['zipSha256'] in text and 'RT-' + task in text and request in text, 'unbound manual review')
                print('RT-' + task, 'checking original records and manual evidence')
                if task.startswith('M'):
                    require(review['maintainerApproved'] is True and review['targetKind'] == 'plcsim', 'simulation not authorized')
                previous = task
            if mode == 'preview':
                require(args['dryRun'] is True and not data.get('mayHaveChanged'), 'preview required')
                if name == 'DownloadPlc':
                    confirm_target(data)
                if task == 'V02':
                    version_control(name, mode, args, data, state)
                preview = args, data
            else:
                if mode in ('apply', 'refuse'):
                    confirm(name, catalog[name]['properties'], args, preview, state)
                observe(task, name, mode, args, data, state)
            # The last or only page; records() has checked the earlier ones.
            complete_evidence(data)


def history():
    # RealMachineStatusGenerator.Table.Cells: runs already contain one worst result per tool and candidate.
    runs = load(MANIFEST / 'real-machine-status.json')
    tools = {row['name']: row for row in load(MANIFEST / 'tools-list.json')['tools']}
    first = {}
    for run in runs:
        first[run['commit']] = min(run['date'], first.get(run['commit'], run['date']))
    failures = []
    for release, version in load(MANIFEST / 'version-tools.json')['releases'].items():
        batches = sorted((r for r in runs if r['release'] == release), key=lambda r: r['commit'])
        batches.sort(key=lambda r: first[r['commit']], reverse=True)
        registered = set(version['tools'])
        cells = defaultdict(list)
        for run in batches:
            for row in run['records']:
                if row['tool'] in registered and row['status'] in ('failed', 'known', 'passed', 'refused-as-designed'):
                    cells[row['tool']].append((run, row))
        for name, records in cells.items():
            run, row = records[0]
            if row['status'] in ('failed', 'known'):
                tool = tools[name]
                failures.append((row['severity'], tool['operation'], tool['category'], name, release, run['commit'],
                                 run['date'], batches[0]['commit'], row.get('code') or '-', any(i['status'] == 'passed' for _, i in records)))
    return sorted(failures, key=lambda item: (('HIGH', 'MEDIUM', 'LOW').index(item[0]), item[1:5]))


def retest():
    rows = history()
    print('severity operation category tool release lastRun date latestCandidate code earlierPass scope action')
    for row in rows:
        level, operation, category, name, release, commit, date, latest, code, earlier = row
        scope = '单列授权' if operation.startswith('ONLINE') else '审批练习工程' if operation in ('SESSION', 'WRITE', 'FILE', 'UI') else '隔离复核'
        action = {'OUTCOME_UNKNOWN': '停止并对账，禁止重放', 'UNSUPPORTED_CAPABILITY': '核对选件和受支持入口',
                  'INVALID_ARGUMENT': '核对当版输入', 'NOT_FOUND': '核对实际对象', 'PRECONDITION_FAILED': '补齐前提',
                  'TARGET_AMBIGUOUS': '确认唯一目标', 'PLAN_STALE': '重新审阅新预览', 'PROJECT_NOT_BOUND': '确认绑定',
                  'CONFIRMATION_REQUIRED': '核对审批', 'NATIVE_OPERATION_FAILED': '核对原生诊断'}.get(code, '补取诊断')
        print(*row, scope, action)
    print('Historical:', len(rows), 'tools:', len({r[3] for r in rows}), 'older:', sum(r[5] != r[7] for r in rows),
          'severity:', dict(Counter(r[0] for r in rows)), 'categories:', dict(Counter(r[2] for r in rows)))


def self_test():
    import unittest

    class Checks(unittest.TestCase):
        def test_release_key_versions(self):
            release_version_self_test()

        def test_plan(self):
            self.assertEqual(RELEASES, ('21', '20'))
            self.assertEqual(set(TASKS), set('S01 S02 S03 S04 H01 H02 H03 P01 P02 P03 P04 P05 C01 U01 U02 A01 V01 V02 M01 M02'.split()))
            self.assertEqual(len(TASKS) * len(RELEASES), 40)
            for release in RELEASES:
                catalog = schemas(release)
                self.assertTrue({name for _, name, _ in plan()} | set(BATCH) <= catalog.keys())
                for task, name, mode in plan():
                    if mode == 'apply':
                        self.assertIn('dryRun', catalog[name]['properties'])

        def test_catalog_examples(self):
            profiles = load(MANIFEST.parent / 'content/reference/tool-examples/calls.json')['profiles']
            for release in RELEASES:
                catalog = schemas(release)
                for name in {step[1] for step in plan()} | set(BATCH):
                    example = profiles['full-engine'].get(name) or profiles['plc-foundation'][name]
                    arguments(catalog[name], example['arguments'])

        def test_version_directories_and_identity(self):
            expected = dict(package='1.2.3', commit='a' * 40, zipSha256='b' * 64)
            for release in RELEASES:
                version = release + '.0'
                run = dict(expected, release=release, tiaVersion=version, date='2026-01-01', runId='example', isolated=True)
                used = set()
                validate_run(run, release, version, expected, used)
                for change in [dict(isolated=False), dict(release='19'), dict(tiaVersion=release + '.1'),
                               dict(commit='c' * 40), dict(package='1.2.4'), dict(zipSha256='d' * 64)]:
                    with self.assertRaises(Blocked):
                        validate_run(dict(run, **change), release, version, expected, set())
                with self.assertRaises(Blocked):
                    validate_run(run, release, version, expected, used)
                with self.assertRaises(FileNotFoundError) as missing:
                    verify(MANIFEST, release, version, expected, set())
                self.assertEqual(Path(missing.exception.filename), MANIFEST / ('V' + release) / 'run.json')

        def test_approval_and_unknown_target(self):
            with self.assertRaises(Blocked):
                check_approval('apply', 'CreateProject', {})
            with self.assertRaises(Blocked):
                check_approval('apply', 'CreateProject', {'approval': 'denied'})
            for target in ['physical', 'unknown']:
                with self.assertRaises(Blocked):
                    confirm_target({'targetKind': target, 'requiresPhysicalConfirmation': False})

        def test_history(self):
            rows = history()
            self.assertEqual(len(rows), len({r[3:5] for r in rows}))
            self.assertTrue(all(r[0] in ('HIGH', 'MEDIUM', 'LOW') for r in rows))

        def test_missing_order_version_duplicate(self):
            catalog = schemas('21')
            row = dict(task='RT-S01', arguments={'fix': False}, reply=sample())
            lines = [json.dumps(row)]
            self.assertEqual(next(records(iter(lines), '21', catalog, set()))[-1], 'sample')
            for evidence, release, seen in [(lines, '21', set()), ([], '21', set()), (lines, '20', set()), (lines, '21', {'sample'}),
                                            ([json.dumps(dict(row, task='RT-H01'))], '21', set())]:
                with self.assertRaises(ValueError):
                    list(records(iter(evidence), release, catalog, seen))

        def test_isolation_and_unknown_outcome_are_blocking(self):
            with self.assertRaises(Blocked):
                binding_step('S02', 'ConnectIsolatedPortal', {}, dict(evidence=dict(verified=True, isolated=False)), {})
            with self.assertRaises(Blocked):
                below('D:/other/Project.ap20', 'D:/run')
            with self.assertRaises(Blocked):
                session('S01', dict(releaseKey='21', sessionState=dict(switches=dict(approval=dict(enabled=True)), unsettled=['id'])),
                        {'release': '21'})

        def test_binding_and_readback(self):
            for release in RELEASES:
                project = 'D:/run/Project.ap' + release
                identity = dict(processId=10, tiaMajorVersion=release_version(release)[0], processStartUtc='2026-01-01T00:00:00Z',
                                projectPath=project, generation=5)
                snapshot = dict(binding=dict(identity=identity), workerGeneration=2, connected=True, unsettled=[],
                                switches=dict(approval=dict(enabled=True)))
                data = dict(releaseKey=release, sessionState=snapshot, processId=10, isAttached=True, ownsProject=True,
                            outputRoot='D:/', projectFile=project)
                state = dict(release=release, process=(10, stamp(identity['processStartUtc'])), root=PureWindowsPath('D:/run'),
                             project=project)
                session('S02', data, state)
                for change in [dict(generation=6), dict(processId=11), dict(projectPath='D:/other.ap21')]:
                    snapshot['binding']['identity'] = dict(identity, **change)
                    with self.assertRaises(Blocked):
                        session('P01', data, state)
                with self.assertRaises(Blocked):
                    plc('P02', 'CompilePlcDiagnostics', {}, dict(state='Success', errorCount=1), state)

        def test_network_selection_matches_actual_zero_based_inventory(self):
            args = dict(deviceItemPath='PLC/CPU', subnetName='PN', interfaceIndex=0)
            before = 'path=/CPU; item=CPU; node=X1; type=Ethernet; connectedSubnet=<none>'
            data = dict(args, candidateNodes=[before], selectedNodeBefore=before, readback=[before.replace('<none>', 'PN')])
            target = dict(subnet='PN')
            artifacts('H02', 'AttachDeviceNodeToSubnet', args, data, target)
            self.assertEqual(target['interface'], 'PLC/CPU')
            for index in (-1, 1):
                with self.assertRaises(Blocked):
                    artifacts('H02', 'AttachDeviceNodeToSubnet', dict(args, interfaceIndex=index), dict(data, interfaceIndex=index), target)
            with self.assertRaises(Blocked):
                artifacts('H02', 'AttachDeviceNodeToSubnet', args, dict(data, readback=[before]), target)

        def test_recorded_device_addressing_needs_every_attribute_read_or_declared_unsupported(self):
            def failures(full, change):
                for row in full['data']['evidence']['registeredAddresses']:
                    for failure in row['attributes']['failures']:
                        change(failure)

            def accept(full):
                full['data']['evidence']['dataComplete'] = True
                full['meta'].update(completeness='complete', warnings=full['meta']['warnings'][1:])
                failures(full, lambda failure: failure.update(unsupported=True))

            def first(full):
                return full['data']['evidence']['registeredAddresses'][0]

            def steps(change):
                full = recorded_addressing()
                change(full)
                return list(parked(full))

            def reading(change):
                return lambda full: (accept(full), change(full))
            # V21 4.5.0 candidate on a CPU 1511C-1 PN: 24 onboard addresses in two pages, reported as partial before this rule.
            with self.assertRaisesRegex(Blocked, 'incomplete result'):
                addressing(steps(lambda full: None))
            self.assertEqual(addressing(steps(accept))['controller'], (['PLC_1'], ['PLC_1']))
            for case, change, reason in (
                    ('nothing unread', lambda full: first(full).update(ownerNotRead=[], ownerUnsupported=[]), None),
                    ('reply without ownerUnsupported', lambda full: first(full).pop('ownerUnsupported'), 'incomplete hardware address owners'),
                    ('genuine owner failure', lambda full: first(full)['ownerNotRead'].append('PositionNumber'), 'incomplete hardware address owners'),
                    ('unsupported but read', lambda full: first(full).update(ownerNotRead=['TypeName']), 'inconsistent'),
                    ('unsupported with a value', lambda full: first(full).update(ownerTypeName='DI'), 'inconsistent'),
                    ('repeated name', lambda full: first(full).update(ownerNotRead=['TypeName'] * 2, ownerUnsupported=['TypeName']), 'inconsistent'),
                    ('unknown name', lambda full: first(full).update(ownerNotRead=['Name'], ownerUnsupported=['Name']), 'inconsistent'),
                    ('genuine address failure', lambda full: first(full)['attributes']['failures'][0].pop('unsupported'), 'unread hardware'),
                    ('genuine record failure', lambda full: full['data']['evidence']['records'].append(
                        dict(attributes=dict(failures=[dict(attribute='Context')]))), 'unread hardware'),
                    ('flag missing', lambda full: full['data']['evidence'].pop('dataComplete'), 'KeyError'),
                    ('not complete', lambda full: full['data']['evidence'].update(dataComplete=False, incompleteReasons=['limit']), 'incomplete hardware'),
                    ('paged', lambda full: full['meta']['paging'].update(nextOffset=100, complete=False), 'unsupported or stalled'),
                    ('limit reached', lambda full: full['data']['evidence'].update(truncated=True), 'truncated evidence')):
                with self.subTest(case=case):
                    if reason is None:
                        addressing(steps(reading(change)))
                    elif reason == 'KeyError':
                        self.assertRaises(KeyError, addressing, steps(reading(change)))
                    else:
                        with self.assertRaisesRegex(Blocked, reason):
                            addressing(steps(reading(change)))

        def test_continuation_needs_every_page_of_one_export_in_order(self):
            full = recorded_addressing()
            full['meta'].update(completeness='complete')
            catalog = schemas('21')

            def join(rows):
                lines = iter([json.dumps(row) for row in rows[1:]])
                reply, pages = reassembled(json.loads(json.dumps(rows[0])), lines, '21', catalog)
                return reply, len(pages), len(list(lines))
            self.assertEqual(join(list(parked(full))), (full, 1, 0))
            self.assertEqual(join(list(parked(full, 4000))), (full, 5, 0))
            short = dict(task='RT-H03', arguments={}, reply=sample())
            self.assertEqual(join([short, short]), (short['reply'], 0, 1))
            # A page boundary inside a surrogate pair, as a UTF-16 slice allows.
            full['data']['summary'] = '\U0001F600' * 5000
            self.assertEqual(join(list(parked(full, 1999)))[0], full)
            full['data']['summary'] = 'Addressing'

            def page(index, change):
                return lambda rows: change(rows[index]['reply'])

            def swap(rows):
                rows[2], rows[3] = rows[3], rows[2]

            def foreign(rows):
                other = recorded_addressing()
                other['data']['summary'] = 'Addressing'
                other['meta'].update(requestId='other', completeness='complete')
                rows[2] = list(parked(other, 4000, 'ex_other'))[2]

            def text(value):
                return lambda reply: reply['data'].update(text=value(reply['data']['text']))
            for case, change, reason in (
                    ('missing middle page', lambda rows: rows.pop(2), 'another export or offset'),
                    ('missing last page', lambda rows: rows.pop(), 'missing continuation page'),
                    ('only the first page', lambda rows: rows.__delitem__(slice(1, None)), 'missing continuation page'),
                    ('reordered pages', swap, 'another export or offset'),
                    ('repeated page', lambda rows: rows.insert(2, rows[1]), 'another export or offset'),
                    ('page of another export', foreign, 'another export'),
                    ('foreign export under our arguments', page(2, lambda reply: reply['data']['export'].update(id='ex_other')), 'another export'),
                    ('changed text', page(2, text(lambda value: value[:-1] + ('x' if value[-1] != 'x' else 'y'))), 'hash mismatch'),
                    ('shortened text', page(2, text(lambda value: value[:-1])), 'out of order'),
                    ('another task', lambda rows: rows[2].update(task='RT-P02'), 'missing continuation page'),
                    ('another tool', page(2, lambda reply: reply['meta'].update(tool='GetDeviceAddressing')), 'failed continuation'),
                    ('another release', page(2, lambda reply: reply['meta'].update(releaseKey='20')), 'failed continuation'),
                    ('early end', page(2, lambda reply: reply['meta']['paging'].update(nextOffset=None, complete=True)), 'page gap'),
                    ('header of another request', page(0, lambda reply: reply['meta'].update(requestId='other')), 'another reply'),
                    ('header hides partial', lambda rows: [row['reply']['meta'].update(completeness='partial') for row in rows], 'another reply')):
                with self.subTest(case=case):
                    rows = json.loads(json.dumps(list(parked(full, 4000))))
                    change(rows)
                    with self.assertRaisesRegex(Blocked, reason):
                        join(rows)

        def test_continuation_requests_count_as_evidence(self):
            full = recorded_addressing()
            full['data']['evidence']['dataComplete'] = True
            full['meta'].update(completeness='complete')
            rows = list(parked(full))
            for seen in ({'page1'}, {full['meta']['requestId']}):
                with self.assertRaisesRegex(Blocked, 'reused'):
                    next(records(iter([json.dumps(row) for row in rows]), '21', schemas('21'), seen, only=('H03',)))
            rows[1]['reply']['meta']['timestamp'] = '2026-12-14T13:18:09Z'
            with self.assertRaisesRegex(Blocked, 'unordered'):
                next(records(iter([json.dumps(row) for row in rows]), '21', schemas('21'), set(), only=('H03',)))

        def test_unsafe_states(self):
            for change in [dict(outcome='partial'), dict(completeness='partial'), dict(execution='partial'),
                           dict(execution='not-started'), dict(warnings=[dict(code='APPROVAL_DISABLED')])]:
                reply = sample()
                reply['meta'].update(change)
                with self.assertRaises(ValueError):
                    checked(reply, '21', 'GetEnvironmentDiagnostics', 'read')
            reply = sample()
            reply.update(ok=False, error=dict(code='OUTCOME_UNKNOWN'))
            with self.assertRaisesRegex(ValueError, 'never replay'):
                checked(reply, '21', 'GetEnvironmentDiagnostics', 'read')

        def test_preview_is_not_execution(self):
            reply = sample()
            reply['meta'].update(tool='SaveProject', execution='completed')
            reply['data'] = {'executed': False}
            with self.assertRaises(ValueError):
                checked(reply, '21', 'SaveProject', 'apply')
            props = schemas('21')['ImportPlcBlock']['properties']
            args = dict(dryRun=False, confirm=True, expectedProjectFile='file', expectedPlanHash='a' * 64)
            preview = {'dryRun': True}, {'evidence': {'planHash': 'a' * 64}}
            confirm('ImportPlcBlock', props, args, preview, {'project': 'file'})
            for change in [dict(dryRun=True), dict(expectedPlanHash='b' * 64), dict(expectedProjectFile='other')]:
                with self.assertRaises(ValueError):
                    confirm('ImportPlcBlock', props, dict(args, **change), preview, {'project': 'file'})

        def test_v02_accepts_reviewed_complete_observation(self):
            for release in RELEASES:
                with self.subTest(release=release):
                    run_v02(release)

                    def branch_connect(rows):
                        # VCI-V20-XML adds filesWritten for successful exports.
                        rows[3]['envelope']['data']['evidence']['filesWritten'] = 4
                    run_v02(release, branch_connect)

                    def verified_rows(rows):
                        for row in rows[6]['envelope']['data']['evidence']['objects']:
                            row['verified'] = True
                    run_v02(release, verified_rows)

        def test_v02_rejects_unverified_equal(self):
            def status(change):
                return lambda rows: change(rows[6]['envelope']['data']['evidence'])

            def unverified_row(evidence):
                evidence['objects'][0]['verified'] = False

            def stored_equal(evidence):
                evidence['objects'][0]['verified'] = False
                evidence.update(unverifiedEqual=1, dataComplete=False)
            cases = {
                'verified=false': (status(unverified_row), 'not equal'),
                'unverifiedEqual=1': (status(lambda e: e.update(unverifiedEqual=1)), 'unverified or incomplete'),
                'dataComplete=false': (status(lambda e: e.update(dataComplete=False)), 'incomplete workspace evidence'),
                'all three': (status(stored_equal), 'incomplete workspace evidence'),
                'verified=null': (status(lambda e: e['objects'][0].update(verified=None)), 'not equal'),
            }
            self.v02_rejects(cases)

        def test_v02_rejects_unmapped_or_incomplete_evidence(self):
            def status(change):
                return lambda rows: change(rows[6]['envelope']['data']['evidence'])

            def evidence(index, **values):
                return lambda rows: rows[index]['envelope']['data']['evidence'].update(values)

            def without(index, key):
                return lambda rows: rows[index]['envelope']['data']['evidence'].pop(key)

            def walk(rows):
                for index in (2, 3):
                    rows[index]['envelope']['data']['evidence']['alreadyMapped'] = 1

            def direction(rows):
                for index in (4, 5):
                    rows[index]['arguments']['direction'] = 'WorkspaceToProject'

            def duplicate(rows):
                items = rows[6]['envelope']['data']['items']
                items.append(items[0].split(' | ')[0] + ' | duplicate mapping | file=x.xml | mappings=2')
            cases = {
                'unmapped file': (status(lambda e: e.update(unmappedFiles=['RT_PLC_Old.xml'])), 'without a mapping'),
                'unmapped scan failed': (status(lambda e: e.update(unmappedFiles=None)), 'scan failed'),
                'unmapped absent': (without(6, 'unmappedFiles'), 'missing workspace evidence'),
                'real sync failed=1 unverifiedEqual=4': (evidence(5, failed=1, unverifiedEqual=4, success=False), 'workspace write'),
                'sync failed=1': (evidence(5, failed=1), 'workspace write'),
                'sync notVerified=1': (evidence(5, notVerified=1), 'workspace write'),
                'sync skippedUnknown=1': (evidence(5, skippedUnknown=1), 'workspace write'),
                'sync dataComplete=false': (evidence(5, dataComplete=False), 'incomplete workspace evidence'),
                'sync written after failure': (evidence(5, writtenFilesAfterFailure=[dict(fileName='RT_PLC_Main.xml', mappingState='unknown')],
                                                        writtenFilesAfterFailureTotal=1), 'workspace write'),
                'connect truncated': (evidence(3, truncated=True), 'truncated'),
                'connect formatEvidenceTruncated': (evidence(3, formatEvidenceTruncated=True), 'truncated'),
                'connect preview formatEvidenceTruncated': (evidence(2, formatEvidenceTruncated=True), 'truncated'),
                'connect notAttempted': (evidence(3, notAttempted=2), 'truncated'),
                'connect formatEvidenceTruncated absent': (without(3, 'formatEvidenceTruncated'), 'missing workspace evidence'),
                'connect formatEvidence absent': (without(3, 'formatEvidence'), 'missing workspace evidence'),
                'status workspace name': (status(lambda e: e.update(workspaceName='RT_Workspace')), 'name or folder'),
                'sync folder': (evidence(5, rootPath='C:\\other\\vci'), 'name or folder'),
                'connect workspace name': (evidence(3, workspaceName='RT_Workspace'), 'name or folder'),
                'sync preview count': (evidence(4, wouldSynchronize=2), 'preview'),
                'connect preview count': (evidence(2, mapped=3), 'preview'),
                'preview may have changed': (evidence(4, mayHaveChanged=True), 'preview'),
                'mapped count differs from walk': (walk, 'walk'),
                'duplicate mapping line': (duplicate, 'not equal'),
                'sync direction': (direction, 'sync direction'),
            }
            self.v02_rejects(cases)

        def test_v02_rejects_unconfirmed_connect_apply(self):
            def connect(**values):
                return lambda rows: rows[3]['envelope']['data']['evidence'].update(values)

            def missing(key):
                return lambda rows: rows[3]['envelope']['data']['evidence'].pop(key)
            cases = {
                'unconfirmed=1': (connect(unconfirmed=1, writeOutcomeUnknown=True), 'workspace write'),
                'writeOutcomeUnknown': (connect(writeOutcomeUnknown=True), 'workspace write'),
                'mappedAfterFailure=1': (connect(mappedAfterFailure=1), 'workspace write'),
                'failed=1': (connect(failed=1), 'workspace write'),
                'unsupported=1': (connect(unsupported=1), 'workspace write'),
                'written after failure': (connect(filesWritten=4, writtenFilesAfterFailure=[dict(fileName='RT_PLC_Main.xml', mappingState='absent')],
                                                  writtenFilesAfterFailureTotal=1), 'workspace write'),
                'written after failure null': (connect(writtenFilesAfterFailure=None), 'workspace write'),
                'unconfirmed absent': (missing('unconfirmed'), 'missing workspace evidence'),
                'mappedAfterFailure absent': (missing('mappedAfterFailure'), 'missing workspace evidence'),
            }
            self.v02_rejects(cases)

        def test_every_task_rejects_truncated_or_incomplete_evidence(self):
            flags = {'top truncated': (dict(truncated=True), 'truncated evidence'),
                     'nested truncated': (dict(evidence=dict(truncated=True)), 'truncated evidence'),
                     'row truncated': (dict(items=[dict(result=dict(truncated=True))]), 'truncated evidence'),
                     'dataComplete false': (dict(evidence=dict(dataComplete=False)), 'incomplete evidence'),
                     'dataComplete null': (dict(items=[dict(dataComplete=None)]), 'incomplete evidence')}
            for release in RELEASES:
                for task in TASKS:
                    steps = list(plan((task,)))
                    run_task(release, task, steps, {})
                    run_task(release, task, steps, dict(evidence=dict(truncated=False, dataComplete=True), items=[dict(truncated=False)]))
                    # Every step of the task, and every flag shape on at least one step of it.
                    for step in range(max(len(steps), len(flags))):
                        label = list(flags)[step % len(flags)]
                        data, reason = flags[label]
                        with self.subTest(release=release, task=task, step=steps[step % len(steps)], case=label):
                            with self.assertRaisesRegex(Blocked, reason):
                                run_task(release, task, steps, data, step % len(steps))

        def test_v02_rejects_flags_outside_the_workspace_evidence(self):
            def flag(index, **values):
                return lambda rows: rows[index]['envelope']['data'].setdefault('evidence', {}).update(values)
            self.v02_rejects({
                'create truncated': (flag(1, truncated=True), 'truncated evidence'),
                'list dataComplete=false': (flag(7, dataComplete=False), 'incomplete evidence'),
                'session dataComplete=false': (flag(8, dataComplete=False), 'incomplete evidence'),
            })

        def test_paged_search_checks_every_page(self):
            def page(offset, following, truncated, **data):
                reply = sample()
                reply['data'] = dict(dict(items=[dict(typeIdentifier=str(offset))], meta=dict(truncated=truncated)), **data)
                reply['meta'].update(tool='SearchHardwareCatalog', requestId='page%d' % offset,
                                     completeness='partial' if following else 'complete',
                                     paging=dict(offset=offset, nextOffset=following, complete=following is None))
                return json.dumps(dict(task='RT-H01', arguments=dict(keyword='CPU', limit=8, offset=offset), reply=reply))
            for truncated in (False, True):
                lines = iter([page(0, 8, True), page(8, None, truncated)])
                data = next(records(lines, '21', schemas('21'), set(), only=('H01',)))[4]
                self.assertEqual([row['typeIdentifier'] for row in data['items']], ['0', '8'])
                if truncated:
                    with self.assertRaisesRegex(Blocked, 'truncated evidence'):
                        complete_evidence(data)
                else:
                    complete_evidence(data)
            # Only the page's own meta.truncated is explained by its successor.
            for case, data, reason in (
                    ('row truncated', dict(items=[dict(typeIdentifier='0', truncated=True)]), 'truncated evidence'),
                    ('row dataComplete=false', dict(items=[dict(typeIdentifier='0', dataComplete=False)]), 'incomplete evidence'),
                    ('evidence truncated', dict(evidence=dict(truncated=True)), 'truncated evidence'),
                    ('meta dataComplete=false', dict(meta=dict(truncated=True, dataComplete=False)), 'incomplete evidence'),
                    ('nested meta truncated', dict(meta=dict(truncated=True, source=dict(truncated=True))), 'truncated evidence')):
                with self.subTest(case=case), self.assertRaisesRegex(Blocked, reason):
                    next(records(iter([page(0, 8, True, **data), page(8, None, False)]), '21', schemas('21'), set(), only=('H01',)))

        def v02_rejects(self, cases):
            for release in RELEASES:
                for label, (change, reason) in cases.items():
                    with self.subTest(release=release, case=label):
                        with self.assertRaisesRegex(Blocked, reason):
                            run_v02(release, change)

    def v02_rows(release):
        """RT-V02 in the shape of bin-build/vm-test/adv450-vci V21/072434 + 072705 and V20/073208, moved under the run folder."""
        run = 'rt45r2v' + release + 'b'
        exports = 'C:\\Users\\SIEMENS\\Desktop\\TIA_MCP_v4.5.0_20261213old\\exports'
        root, workspace = exports + '\\' + run, 'RT_VCI_Fix'
        project, folder = root + '\\' + run + '.ap' + release, root + '\\vci'
        names = ['RT_PLC_RT_Tags', 'RT_PLC_默认变量表', 'RT_PLC_FC_Add', 'RT_PLC_Main']
        identity = dict(tiaMajorVersion=release_version(release)[0], processId=14064, processStartUtc='2026-12-14T15:27:08Z',
                        projectPath=project, projectName=run, generation=2)
        stages = dict(write='done', readback='not-done', compile='not-applicable', save='not-done',
                      download='not-applicable', behavior='not-applicable')
        rows = []

        def add(tool, arguments, data, kind='read', partial=False):
            warnings = [dict(code='UNVERIFIED_BEHAVIOR', message='Native behavior retains the current policy.', details={})]
            if partial:
                warnings.append(dict(code='INCOMPLETE_DATA', message='The observation covers only the reported scope.', details={}))
            meta = dict(timestamp='2026-12-14T15:28:%02dZ' % len(rows), releaseKey=release, tool=tool,
                        requestId='%032x' % (0x0a450 + len(rows)), outcome='succeeded',
                        execution='completed' if kind == 'apply' else 'read-only', behaviorPolicy='current',
                        completeness='partial' if partial else 'complete', paging=None, warnings=warnings)
            if kind == 'apply' and tool != 'SynchronizeVersionControlWorkspace':
                meta['stages'] = dict(stages)
            row = dict(task='RT-V02', arguments=arguments, envelope=dict(schemaVersion=4, ok=True, data=data, error=None, meta=meta))
            if kind == 'apply':
                row['approval'] = 'approved'
            if partial:
                row['observationReviewed'] = True
            rows.append(row)

        plan_hash = 'c' * 64
        create = dict(workspaceName=workspace, folderPath=folder, dryRun=True, expectedProjectFile=project)
        planned = dict(plannedChanges=dict(workspaceName=workspace, folderPath=folder), planHash=plan_hash,
                       targetIdentity=dict(identity=identity), targetBound=True)
        add('CreateVersionControlWorkspace', create, dict(planned, summary='would be created', dryRun=True, mayHaveChanged=False,
            evidence=dict(success=True, dryRun=True, mayHaveChanged=False, rootPath=folder)))
        add('CreateVersionControlWorkspace', dict(create, dryRun=False, expectedPlanHash=plan_hash),
            dict(planned, summary='was created', dryRun=False, evidence=dict(success=True)), 'apply')
        for dry in (True, False):
            walk = [dict(node=i, kind='structural', query='not-queried', outcome='children', item=i) for i in range(1, 47)]
            walk += [dict(node=46 + i, kind='object', query='supported', outcome='mapped', item=46 + i) for i in range(1, 5)]
            add('ConnectProjectToWorkspace', dict(workspaceName=workspace, dryRun=dry), dict(
                items=[run + ' | traversal only'] + [name + ' | mapped' for name in names], summary='4 object(s) mapped',
                evidence=dict(success=True, workspaceName=workspace, rootPath=folder, dryRun=dry, visited=50, mapped=4, alreadyMapped=0,
                              unsupported=0, failed=0, truncated=False, nativeMessage=None, exportsIssued=0 if dry else 4, reused=0,
                              queryRefusals=0, mappedAfterFailure=0, unconfirmed=0, mayHaveChanged=not dry, writeOutcomeUnknown=False,
                              formatEvidence=walk, formatEvidenceTruncated=False)), 'preview' if dry else 'apply')
        for dry in (True, False):
            add('SynchronizeVersionControlWorkspace', dict(workspaceName=workspace, direction='ProjectToWorkspace', changedOnly=False,
                                                           dryRun=dry), dict(
                items=[], summary='nothing selected to synchronize',
                evidence=dict(success=True, dryRun=dry, synchronized=0, failed=0, skippedEqual=4, unverifiedEqual=0, skippedUnknown=0,
                              dataComplete=True, verifiedEqual=0, notVerified=0, wouldVerify=0, workspaceName=workspace, rootPath=folder,
                              exportsIssued=0, mayHaveChanged=False, unconfirmed=0, writeOutcomeUnknown=False, nativeMessage=None)),
                'preview' if dry else 'apply')
        objects = [dict(name=name, compareState='Equal', error=None, filePath=folder + '\\' + name, fileFormat='SimaticML') for name in names]
        add('GetVersionControlStatus', dict(workspaceName=workspace, changedOnly=False), dict(
            items=[o['name'] + ' | Equal | file=' + o['filePath'] + ' | format=SimaticML' for o in objects], summary='in sync',
            evidence=dict(success=True, workspaceName=workspace, rootPath=folder, total=4, differing=0, unknown=0, dataComplete=True,
                          unverifiedEqual=0, objects=objects, unmappedFiles=[])), partial=True)
        add('ListVersionControlWorkspaces', {}, dict(items=[], summary='2 workspace(s)', evidence=dict(success=True, workspaces=[
            dict(name='RT_Workspace', rootPath=exports + '\\vci', mappedObjectCount=0, language='zh-CN'),
            dict(name=workspace, rootPath=folder, mappedObjectCount=4, language='zh-CN')])), partial=True)
        snapshot = dict(binding=dict(identity=identity), connected=True, workerGeneration=1, unsettled=[], settled=[], workerFault=None,
                        disconnected=False, switches=dict(approval=dict(enabled=True, readOnly=False)))
        add('GetSessionState', {}, dict(releaseKey=release, isAttached=True, processId=14064, projectFile=project, ownsProject=True,
                                        sessionState=snapshot, outputRoot=exports), partial=True)
        start = dict(root=PureWindowsPath(root), project=project, process=(14064, stamp(identity['processStartUtc'])), binding=(2, 1))
        return run, rows, start

    def run_v02(release, change=None):
        """Drive the RT-V02 rows through verify(): run.json, calls.jsonl and the signed review note."""
        import tempfile
        run, rows, start = v02_rows(release)
        if change:
            change(rows)
        expected = dict(package='4.5.0', commit='a' * 40, zipSha256='b' * 64)
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp) / ('V' + release)
            folder.mkdir()
            first, lines = rows[0]['envelope']['meta']['requestId'], []
            for row in rows:
                body = json.dumps(row.pop('envelope'), ensure_ascii=False)
                lines.append(json.dumps(dict(row, reply=dict(content=[dict(type='text', text=body)])), ensure_ascii=False))
            (folder / 'calls.jsonl').write_text('\n'.join(lines) + '\n', encoding='utf-8')
            note = folder / 'RT-V02.md'
            note.write_text('RT-V02 ' + expected['zipSha256'] + ' ' + first + '\n', encoding='utf-8')
            review = dict(status='verified', sha256=digest(note))
            (folder / 'run.json').write_text(json.dumps(dict(expected, release=release, tiaVersion=release + '.0', date='2026-12-14',
                                                             runId=run, isolated=True, reviews={'RT-V02': review})), encoding='utf-8')
            verify(Path(temp), release, release + '.0', expected, set(), only=('V02',), start=start)

    def run_task(release, task, steps, data, flagged=None):
        """Drive one task through verify() with the tool-specific checks stubbed; only step `flagged` carries data."""
        import tempfile
        from unittest import mock

        def rows(*_):
            for index, (_, name, mode) in enumerate(steps):
                yield task, name, mode, dict(dryRun=mode == 'preview'), data if flagged in (None, index) else {}, 'sample'
        expected = dict(package='4.6.0', commit='a' * 40, zipSha256='b' * 64)
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp) / ('V' + release)
            folder.mkdir()
            (folder / 'calls.jsonl').touch()
            note = folder / ('RT-' + task + '.md')
            note.write_text('RT-' + task + ' ' + expected['zipSha256'] + ' sample\n', encoding='utf-8')
            review = dict(status='verified', sha256=digest(note), maintainerApproved=True, targetKind='plcsim')
            (folder / 'run.json').write_text(json.dumps(dict(expected, release=release, tiaVersion=release + '.0', date='2026-12-14',
                                                             runId='example', isolated=True, reviews={'RT-' + task: review})), encoding='utf-8')
            stubs = {name: lambda *_: None for name in ('observe', 'confirm', 'confirm_target', 'version_control', 'print')}
            with mock.patch.dict(globals(), stubs, records=rows):
                verify(Path(temp), release, release + '.0', expected, set())

    def recorded_addressing():
        """A V21 reply of 2026-12-14 (bin-build/vm-test/adv450-r2) with its station and request renamed."""
        return load(MANIFEST.parent / 'tests/TestFixtures/GetDeviceAddressing-V21.json')

    def parked(full, size=11148, export_id='ex_fixture'):
        """The rows of one reply the host parked: its first characters, then each GetExportContent page."""
        raw = json.dumps(full, separators=(',', ':'), ensure_ascii=False)
        units, meta = raw.encode('utf-16-le'), full['meta']
        total = len(units) // 2
        export = dict(id=export_id, mediaType='application/json', byteLength=len(raw.encode()), totalLength=total, tool=meta['tool'], target='',
                      sha256=hashlib.sha256(raw.encode()).hexdigest())
        for index, start in enumerate(range(0, total, size)):
            text = units[start * 2:(start + size) * 2].decode('utf-16-le', 'surrogatepass')
            end = min(start + size, total)
            paging = dict(mode='offset', offset=start, limit=20000, nextOffset=None if end == total else end, cursor=None, nextCursor=None,
                          total=total, complete=end == total, unit='utf16')
            data = dict(export=export, returned=end - start, text=text)
            follow = dict(exportId=export_id, offset=end, limit=20000)
            if index == 0:
                yield dict(task='RT-H03', arguments=dict(devicePath=['PLC_1'], itemPath=['PLC_1']), reply=dict(
                    schemaVersion=4, ok=True, error=None, data=dict(data, continuation=dict(name='GetExportContent', arguments=follow)),
                    meta=dict(meta, paging=paging)))
            else:
                yield dict(task='RT-H03', arguments=dict(follow, offset=start), reply=dict(
                    schemaVersion=4, ok=True, error=None, data=data, meta=dict(meta, tool='GetExportContent', requestId='page%d' % index,
                                                                               completeness='complete', warnings=[], paging=paging)))

    def addressing(rows):
        """Judge the GetDeviceAddressing step of RT-H03 as verify() does."""
        lines = iter([json.dumps(row, ensure_ascii=False) for row in rows])
        _, name, _, args, data, _ = next(records(lines, '21', schemas('21'), set(), only=('H03',)))
        state = {}
        artifacts('H03', name, args, data, state)
        complete_evidence(data)
        return state

    def sample():
        return dict(schemaVersion=4, ok=True, error=None, data={'ready': True},
                    meta=dict(releaseKey='21', tool='GetEnvironmentDiagnostics', execution='read-only', completeness='complete',
                              outcome='succeeded', requestId='sample', warnings=[], paging=None, timestamp='2026-01-01T00:00:00Z'))

    return unittest.TextTestRunner().run(unittest.defaultTestLoader.loadTestsFromTestCase(Checks)).wasSuccessful()


def main(progress):
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group(required=True)
    modes.add_argument('--list', action='store_true')
    modes.add_argument('--history', action='store_true')
    modes.add_argument('--self-test', action='store_true')
    modes.add_argument('--verify', type=Path, metavar='ROOT')
    parser.add_argument('--candidate', type=Path)
    parser.add_argument('--zip', type=Path)
    parser.add_argument('--tia21')
    parser.add_argument('--tia20')
    args = parser.parse_args()
    if args.self_test:
        return 0 if self_test() else 1
    if args.history:
        retest()
    elif args.list:
        print('Read in order. + preview/apply, ! direct effect, - preview/expected refusal. See docs/manuals/real-machine-testing.md',
              file=sys.stderr)
        for release in RELEASES:
            schemas(release)
            for task, (title, sequence) in TASKS.items():
                print('V' + release, 'RT-' + task, 'NOT RUN', title, sequence, 'GetSessionState')
    else:
        if not all([args.candidate, args.zip, args.tia21, args.tia20]):
            parser.error('--verify needs --candidate --zip --tia21 --tia20')
        require(all(not path.anchor.startswith('\\\\') for path in (args.candidate, args.zip, args.verify)), 'local paths only')
        progress['step'] = 'candidate.json / ZIP'
        expected = candidate_identity(args.candidate, args.zip)
        seen = set()
        for release in RELEASES:
            progress['step'] = 'V' + release + ' run.json / calls.jsonl'
            verify(args.verify, release, getattr(args, 'tia' + release), expected, seen, progress)
        print('40/40 evidence sets verified offline. No calls made. No ledger written.')
    return 0


if __name__ == '__main__':
    progress = {}
    try:
        sys.exit(main(progress))
    except (ValueError, KeyError, TypeError, IndexError, AttributeError, OSError) as error:
        # Never print caller paths, arguments or raw server diagnostics.
        print('BLOCKED / NOT RUN:', progress.get('step', ''), error if isinstance(error, Blocked) else type(error).__name__,
              file=sys.stderr)
        sys.exit(1)
