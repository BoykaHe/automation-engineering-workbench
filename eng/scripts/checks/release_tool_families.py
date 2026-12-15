"""Read the reviewed availability table also compiled by the host and workers."""
import re
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[3]
RELEASE_SOURCE = ROOT / 'src/Openness/Adapters.Contracts/Releases/OpennessApi.AssemblyIdentity.cs'


def release_keys(source):
    # Only the registered rows count. A constructor elsewhere is not a supported release.
    tables = re.findall(r'\bReadOnlyCollection\s*<\s*TiaRelease\s*>\s+All\s*\{\s*get\s*;\s*\}\s*=\s*'
                        r'Array\s*\.\s*AsReadOnly\s*\(\s*new\s*\[\s*\]\s*\{((?:[^{}]|\{[^{}]*\})*)\}\s*\)\s*;', source)
    if len(tables) != 1:
        raise ValueError('Expected one TiaRelease.All initializer')
    body = re.sub(r'^\s*//[^\n]*\n', '', tables[0], flags=re.M).strip()
    # A row may end with an initializer of the two reviewed row properties (V21.1: its registry suffix and the unverified marker).
    field = r'(?:RegistrySuffix\s*=\s*"[0-9._]+"|RealMachineVerified\s*=\s*(?:true|false))'
    row = (r'new\s+TiaRelease\s*\(\s*"([0-9.a-z]+)"\s*,\s*[^(){}]+\)(?:\s*\{\s*' + field + r'(?:\s*,\s*' + field + r')*\s*\})?')
    if not re.fullmatch(row + r'(?:\s*,\s*' + row + r')*\s*,?', body):
        raise ValueError('Empty or unparsed TiaRelease.All row')
    keys = tuple(re.findall(row, body))
    matrix = ElementTree.parse(ROOT / 'eng/msbuild/TiaReleases.props')
    expected = tuple(item.get('Include') for item in matrix.iter('TiaRelease'))
    if len(keys) != len(set(keys)) or keys != expected or ';'.join(keys) != matrix.findtext('.//TiaReleaseKeys'):
        raise ValueError(f'TiaRelease.All keys {keys} must match the ordered release matrix {expected}')
    return keys


RELEASES = release_keys(RELEASE_SOURCE.read_text('utf-8-sig'))


def release_version(key):
    """(major, minor) of a release key for sorting and major-version comparisons: '14sp1' is (14, 1), '21' is (21, 0), '21.1' is (21, 1)."""
    match = re.fullmatch(r'([0-9]+)(?:(?:\.|sp)([0-9]+))?', key)
    if not match:
        raise ValueError(f'Not a release key: {key!r}')
    return int(match[1]), int(match[2] or 0)


# V20 and later need an explicit PLC worker for a capture without TIA; V21 split the SDK assemblies and moved them into net48.
ENGINE_RELEASES = tuple(key for key in RELEASES if release_version(key)[0] >= 20)
EARLIER_RELEASES = tuple(key for key in RELEASES if key not in ENGINE_RELEASES)
SPLIT_RELEASES = tuple(key for key in RELEASES if release_version(key)[0] >= 21)


def public_api_directory(api_root, key):
    """The SDK folder of a release below the PublicAPI root, as its row in eng/msbuild/TiaReleases.props names it."""
    matrix = ElementTree.parse(ROOT / 'eng/msbuild/TiaReleases.props')
    return Path(api_root) / next(item.get('PublicApi') for item in matrix.iter('TiaRelease') if item.get('Include') == key)


def release_version_self_test():
    expected = {'14sp1': (14, 1), '15.1': (15, 1), '21': (21, 0), '21.1': (21, 1)}
    for key, version in expected.items():
        if release_version(key) != version:
            raise AssertionError(f'{key}: {release_version(key)} is not {version}')
    if sorted(['21.1', '15.1', '21', '14sp1', '9'], key=release_version) != ['9', '14sp1', '15.1', '21', '21.1']:
        raise AssertionError('Release keys are not ordered by version')
    if sorted(RELEASES, key=release_version) != list(RELEASES):
        raise AssertionError('The registered releases are not in version order')
    if ENGINE_RELEASES != ('20', '21', '21.1') or SPLIT_RELEASES != ('21', '21.1') or len(EARLIER_RELEASES) != 6:
        raise AssertionError('The release groups differ')
    if public_api_directory('sdk', '21.1') != Path('sdk/TIA_V21.1_PublicAPI/V21.1/net48'):
        raise AssertionError('The V21.1 SDK folder differs')
    for key in ('', 'V21', '21.', '21.1.0', '21_1', ' 21'):
        try:
            release_version(key)
        except ValueError:
            continue
        raise AssertionError(f'Accepted {key!r} as a release key')


RELEASE_LIST_PATTERN = r'(?:new\[\]\s*\{[^}]+\}|ReleaseRange\.(?:All\b|Since\("[^"\n]+"\)|Between\("[^"\n]+",\s*"[^"\n]+"\)))'


def expand_releases(expression):
    if expression.startswith('new[]'):
        return re.findall(r'"([^"\n]+)"', expression)
    if expression == 'ReleaseRange.All':
        return list(RELEASES)
    endpoints = re.findall(r'"([^"\n]+)"', expression)
    assert all(key in RELEASES for key in endpoints), ("Unknown release key", endpoints)
    first = RELEASES.index(endpoints[0])
    last = RELEASES.index(endpoints[1]) if len(endpoints) == 2 else len(RELEASES) - 1
    assert first <= last, ("Reversed release range", endpoints)
    return list(RELEASES[first:last + 1])


def parse(source):
    # The optional fifth argument contains action switches; it does not change
    # the tool roster and must not cause a partially supported family to vanish.
    rows = re.findall(r'new Family\("([^"\n]+)",\s*"([^"\n]+)",\s*(' + RELEASE_LIST_PATTERN + r'),\s*new\[\]\s*\{([^}]+)\}\s*(?=[,)])', source)
    assert rows, "No reviewed ported-family availability rows"
    assert len(rows) == len(re.findall(r'\bnew\s+Family\s*\(', source)), "Unparsed ported-family availability row"
    result = {}
    for name, prefix, releases, tools in rows:
        assert name not in result, ("Duplicate ported family", name)
        releases = expand_releases(releases)
        tools = re.findall(r'"([^"\n]+)"', tools)
        assert releases and len(releases) == len(set(releases))
        assert set(releases) <= set(RELEASES)
        assert tools and len(tools) == len(set(tools))
        assert not set(tools) & {t for f in result.values() for t in f["tools"]}, "Duplicate ported tool"
        result[name] = {"prefix": prefix, "releases": releases, "tools": tools}
    overrides = re.search(r'\bToolReleases\s*=\s*new Dictionary<string, string\[\]>\([^)]*\)\s*\{(.*?)\n\s*\};', source, re.S)
    assert overrides or not re.search(r'\bToolReleases\s*=', source), "Unparsed per-tool availability overrides"
    if overrides:
        entries = re.findall(r'\["([^"\n]+)"\]\s*=\s*(' + RELEASE_LIST_PATTERN + r'|Array\.Empty<string>\(\))', overrides.group(1))
        assert len(entries) == overrides.group(1).count('=')
        for tool, releases in entries:
            owners = [f for f in result.values() if tool in f["tools"]]
            assert len(owners) == 1, ("Unknown per-tool availability override", tool)
            owner = owners[0]
            if releases == 'Array.Empty<string>()':
                releases = []
            else:
                releases = expand_releases(releases)
                assert releases and len(releases) == len(set(releases)) and set(releases) <= set(owner["releases"])
            assert tool not in owner.setdefault("tool_releases", {})
            owner["tool_releases"][tool] = releases
    return result


def families(root):
    return parse((Path(root) / "src/Openness/Adapters.Contracts/Releases/ReleaseToolFamilies.cs").read_text("utf-8-sig"))


def additions(root, release):
    return {tool for family in families(root).values() if release in family["releases"] for tool in family["tools"]
            if release in family.get("tool_releases", {}).get(tool, family["releases"])}


def withheld(root, release):
    return {tool for family in families(root).values() for tool in family['tools']} - additions(root, release)


def foundation_candidates(root):
    source = (Path(root) / "src/Openness/Adapters.Contracts/Releases/ReleaseToolFamilies.cs").read_text("utf-8-sig")
    match = re.search(r'FoundationCandidates\s*=\s*(?:\{([^}]+)\}|Array\.AsReadOnly\(new string\[\]\s*\{([^}]+)\}\s*\))\s*;', source)
    assert match, "Missing reviewed Foundation candidate declarations"
    return set(re.findall(r'"([^"\n]+)"', (match[1] or match[2])))
