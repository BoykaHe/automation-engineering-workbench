"""Overlap real host replies and session notifications without connecting to TIA."""
import argparse
import importlib.util
import json
from contextlib import ExitStack
from pathlib import Path

from offline_fixtures import HANG_GUARD_SECONDS, fixture_directory

spec = importlib.util.spec_from_file_location('framing_resources', Path(__file__).with_name('Test-ResourceDiscovery.py'))
resources = importlib.util.module_from_spec(spec)
spec.loader.exec_module(resources)


LEGACY = ('2024-11-05', '2025-03-26', '2025-06-18', '2025-11-25')
MODERN = '2026-07-28'
NAMESPACE = 'io.modelcontextprotocol/'
CLIENT = {'name': 'transport-revision-check', 'version': '1'}


def metadata(version=MODERN):
    return {NAMESPACE + 'protocolVersion': version, NAMESPACE + 'clientCapabilities': {}, NAMESPACE + 'clientInfo': CLIENT}


def envelope(result):
    body = json.loads(result['content'][0]['text'])
    resources.require(body == result['structuredContent'] and body['schemaVersion'] == 4, 'V4 response changed')
    resources.require(result['isError'] == (not body['ok']), 'MCP and V4 error indicators differ')
    return body


def check_revision(send_rpc, revision, initialized):
    if revision == MODERN:
        discovery = send_rpc('server/discover', {})
        resources.require(discovery['supportedVersions'] == [MODERN], 'Unexpected discovery versions')
        resources.require('tools' in discovery['capabilities'], 'Missing discovery tools capability')
    else:
        result = send_rpc('initialize', {'protocolVersion': revision, 'capabilities': {}, 'clientInfo': CLIENT})
        resources.require(result['protocolVersion'] == revision and 'tools' in result['capabilities'], 'Incorrect negotiation: ' + revision)
        initialized()
    # Discovery alone does not select an era. List tools with metadata before testing modern errors.
    names, params = [], {}
    while True:
        page = send_rpc('tools/list', params)
        names.extend(tool['name'] for tool in page['tools'])
        if not page.get('nextCursor'):
            break
        params = {'cursor': page['nextCursor']}
    resources.require(len(set(names)) == len(names) and {'GetToolUsage', 'GetSessionState', 'GetCallResult'} <= set(names),
                      'Missing or duplicate tools: ' + revision)
    usage = envelope(send_rpc('tools/call', {'name': 'GetToolUsage', 'arguments': {'toolName': 'GetSessionState'}}))
    resources.require(usage['ok'] and usage['meta']['tool'] == 'GetToolUsage', 'Tool failed: ' + revision)
    invalid = envelope(send_rpc('tools/call', {'name': 'GetToolUsage', 'arguments': {'toolName': 'NoSuchTool'}}))
    resources.require(invalid['error']['code'] == 'INVALID_ARGUMENT' and invalid['meta']['execution'] == 'not-started',
                      'Tool rejection changed: ' + revision)
    return names, usage['meta']['requestId']


def isolated_results(first, second):
    resources.require(first[1] and second[1] and first[1] != second[1], 'Request IDs must be independent')
    for (send_rpc, own), (_, other) in ((first, second), (second, first)):
        missing = envelope(send_rpc('tools/call', {'name': 'GetCallResult', 'arguments': {'requestId': other}}))
        resources.require(missing['error']['code'] == 'NOT_FOUND', 'Another session supplied a retained result')
        stored = envelope(send_rpc('tools/call', {'name': 'GetCallResult', 'arguments': {'requestId': own}}))
        resources.require(stored['ok'] and stored['meta']['requestId'] == own and stored['meta']['tool'] == 'GetToolUsage',
                          'The session lost its own retained result')


def stdio_probe(rpc, revision):
    sequence = 0

    def send_rpc(method, params):
        nonlocal sequence
        sequence += 1
        if revision == MODERN:
            params = dict(params, _meta=metadata())
        response = rpc(method, sequence, params)
        resources.require('error' not in response, str(response.get('error')))
        result = response['result']
        if revision == MODERN:
            info = result['_meta'][NAMESPACE + 'serverInfo']
            resources.require(result['resultType'] == 'complete' and info['name'] and info['version'], 'Incomplete response metadata')
            if method in ('server/discover', 'tools/list'):
                resources.require(result['ttlMs'] == 0 and result['cacheScope'] == 'private', 'Unexpected cache policy')
        else:
            resources.require('resultType' not in result, 'Legacy response contains modern fields')
        return result

    names, request_id = check_revision(send_rpc, revision, lambda: rpc('notifications/initialized', notification=True))
    if revision == MODERN:
        for params, code in (({}, -32602), ({'_meta': {NAMESPACE + 'protocolVersion': MODERN}}, -32602),
                             ({'_meta': metadata('2099-01-01')}, -32022)):
            sequence += 1
            error = rpc('tools/list', sequence, params)['error']
            resources.require(error['code'] == code, 'Wrong modern metadata error: ' + str(error))
        resources.require(error['data']['supported'] == [MODERN] and error['data']['requested'] == '2099-01-01',
                          'Unsupported version evidence changed')
    return names, (send_rpc, request_id)


def stdio_revisions(exe, release, output):
    records = []
    # Keep one pair alive concurrently. The other revisions need only one host at a time.
    for revisions in ((LEGACY[0],), (LEGACY[1],), (LEGACY[2], MODERN), (LEGACY[3],)):
        owned, probes = [], []
        with ExitStack() as stack:
            for revision in revisions:
                scratch = stack.enter_context(fixture_directory('stdio-revision-'))
                evidence = output / 'stdio-revisions' / revision
                evidence.mkdir(parents=True, exist_ok=True)
                rpc, _, _ = stack.enter_context(resources.server(
                    exe, None, release, 'stdio', 'full', env_overrides={'TIA_MCP_DATA_DIRECTORY': scratch, 'TiaPortalLocation': ''},
                    evidence_directory=evidence, process_observer=owned.append, stdio_exit_timeout=HANG_GUARD_SECONDS))
                names, probe = stdio_probe(rpc, revision)
                probes.append(probe)
                records.append(dict(protocolVersion=revision, hostPid=owned[-1].pid, tools=len(names)))
            if len(probes) == 2:
                resources.require(owned[0].pid != owned[1].pid and all(process.poll() is None for process in owned),
                                  'Legacy and modern stdio must use separate live hosts')
                isolated_results(*probes)
        resources.require(all(process.returncode == 0 for process in owned), 'Revision host did not exit cleanly')
    return records


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--exe', required=True, type=Path)
    parser.add_argument('--release', default='19', choices=('14sp1', '15.1', '16', '17', '18', '19', '20', '21'))
    parser.add_argument('--iterations', type=int, default=10000)
    parser.add_argument('--batch-size', type=int, default=16)
    parser.add_argument('--output', required=True, type=Path)
    args = parser.parse_args()
    if args.iterations < 1 or args.batch_size < 1:
        parser.error('iterations and batch-size must be positive')
    args.output.mkdir(parents=True, exist_ok=True)
    report = dict(release=args.release, requestedIterations=args.iterations, completedIterations=0,
                  replies=0, sessionNotifications=0, nativeTiaExecuted=False, passed=False)
    try:
        with fixture_directory('stdio-framing-') as scratch:
            owned = []
            with resources.server(args.exe, None, args.release, 'stdio', 'full',
                                  env_overrides={'TIA_MCP_DATA_DIRECTORY': scratch, 'TiaPortalLocation': ''},
                                  evidence_directory=args.output, process_observer=owned.append) as (rpc, _, _):
                initialized = rpc('initialize', 0, {'protocolVersion': '2025-03-26', 'capabilities': {},
                                                   'clientInfo': {'name': 'stdio-framing-stress', 'version': '1'}})
                resources.require('result' in initialized, 'Host initialization failed')
                rpc('notifications/initialized', notification=True)
                for start in range(0, args.iterations, args.batch_size):
                    count = min(args.batch_size, args.iterations - start)
                    requests = []
                    for index in range(start, start + count):
                        requests.extend([
                            {'jsonrpc': '2.0', 'id': index * 2 + 1, 'method': 'tools/call',
                             'params': {'name': 'GetToolUsage', 'arguments': {'__invalid': True},
                                        '_meta': {'progressToken': f'framing-{index}'}}},
                            {'jsonrpc': '2.0', 'id': index * 2 + 2, 'method': 'ping', 'params': {}}
                        ])
                    replies, notifications = rpc.batch(requests)
                    for request in requests:
                        reply = replies[request['id']]
                        resources.require('error' not in reply, 'Concurrent request failed: ' + str(reply))
                        if request['method'] == 'tools/call':
                            result = reply['result']
                            body = json.loads(result['content'][0]['text'])
                            resources.require(result['isError'] and body == result['structuredContent'],
                                              'Invalid arguments must retain the V4 rejection envelope')
                            resources.require(body['error']['code'] == 'INVALID_ARGUMENT' and
                                              body['meta']['execution'] == 'not-started',
                                              'Stress request reached an operation')
                        else:
                            resources.require(reply['result'] == {}, 'Ping response changed')
                    report['completedIterations'] += count
                    report['replies'] += len(replies)
                    report['sessionNotifications'] += sum(
                        message.get('method') == 'notifications/tiamcp/sessionState' for message in notifications)
                resources.require(report['sessionNotifications'] > 0, 'Stress must overlap real session notifications and replies')
            resources.require(owned[0].returncode == 0, 'Stress host must exit normally after STDIN closes')
            report['protocolRevisions'] = stdio_revisions(args.exe, args.release, args.output)
            report['passed'] = True
    finally:
        (args.output / 'result.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
        print(json.dumps(report))


if __name__ == '__main__':
    main()
