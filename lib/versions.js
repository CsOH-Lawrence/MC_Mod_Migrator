'use strict';

const cmp = (a, b) => a < b ? -1 : a > b ? 1 : 0;
const numeric = text => /^\d+$/.test(text);
function semver(version) {
  const m = /^(\d+(?:\.\d+)*)(?:-([\da-zA-Z.-]*))?(?:\+[\da-zA-Z.-]+)?$/.exec(version);
  return m && { core: m[1].split('.').map(BigInt), pre: m[2]?.split('.') };
}
function compareSemver(a, b) {
  for (let i = 0; i < Math.max(a.core.length, b.core.length); i++) {
    const n = cmp(a.core[i] || 0n, b.core[i] || 0n);
    if (n) return n;
  }
  if (!a.pre || !b.pre) return cmp(!a.pre, !b.pre);
  for (let i = 0; i < Math.min(a.pre.length, b.pre.length); i++) {
    const x = a.pre[i], y = b.pre[i];
    if (x === y) continue;
    if (x === '' || y === '') return x === '' ? -1 : 1;
    if (numeric(x) && numeric(y)) return cmp(BigInt(x), BigInt(y));
    if (numeric(x) !== numeric(y)) return numeric(x) ? -1 : 1;
    return cmp(x,y);
  }
  return cmp(a.pre.length, b.pre.length);
}
function fabricTest(version, rule) {
  if (Array.isArray(rule)) return rule.some(r => fabricTest(version, r));
  if (typeof rule !== 'string') return false;
  const actual = semver(version);
  return rule.trim().split(/\s+/).every(term => {
    if (term === '*' || !term) return true;
    const [, op, target] = /^(>=|<=|>|<|=|~|\^)?(.*)$/.exec(term);
    const wildcard = /^(\d+(?:\.\d+)*)(?:\.(?:x|\*))+$/i.exec(target);
    if (wildcard) return (!op || op === '=') && !!actual && wildcard[1].split('.').every((n, i) => BigInt(n) === (actual.core[i] || 0n));
    const expected = semver(target);
    if (!actual || !expected) return !['>', '<'].includes(op) && version === target;
    const order = compareSemver(actual, expected);
    if (op === '~' || op === '^') return order >= 0 && actual.core[0] === expected.core[0] && (op === '^' || (actual.core[1] || 0n) === (expected.core[1] || 0n));
    return ({ '>': order > 0, '>=': order >= 0, '<': order < 0, '<=': order <= 0, '=': !order, undefined: !order })[op];
  });
}

const ranks = ['alpha', 'beta', 'milestone', 'rc', 'snapshot', '', 'sp'];
const normalizeQualifier = q => ['final', 'ga', 'release'].includes(q) ? '' : q === 'cr' ? 'rc' : q;
function mavenTokens(version) {
  const parts = [], tokens = version.toLowerCase().match(/[._-]|\d+|[^0-9._-]+/g) || [];
  function trim() { while (parts.length && ['',0n].includes(parts.at(-1).value)) parts.pop(); }
  let separator = '.', previousWasValue = false;
  for (let i = 0; i < tokens.length; i++) {
    const t = tokens[i];
    if (['.', '-', '_'].includes(t)) {
      if (!previousWasValue) parts.push({ value: 0n, separator });
      separator = t === '.' ? '.' : '-'; previousWasValue = false; continue;
    }
    if (previousWasValue) separator = '-';
    if (separator === '-') trim();
    let value = numeric(t) ? BigInt(t) : normalizeQualifier(t);
    if (numeric(tokens[i + 1] || '')) value = ({ a:'alpha', b:'beta', m:'milestone' })[t] || value;
    parts.push({ value, separator }); previousWasValue = true;
  }
  trim(); return parts;
}
function mavenCompare(a, b) {
  const left = mavenTokens(a), right = mavenTokens(b);
  for (let i = 0; i < Math.max(left.length, right.length); i++) {
    const pad = token => ({ separator: token.separator, value: typeof token.value === 'bigint' ? 0n : '' });
    const x = left[i] || pad(right[i]), y = right[i] || pad(left[i]);
    const xn = typeof x.value === 'bigint', yn = typeof y.value === 'bigint';
    let order;
    if (xn !== yn) order = xn ? 1 : -1;
    else if (xn) order = x.separator === y.separator ? cmp(x.value, y.value) : x.separator === '.' ? 1 : -1;
    else {
      const rank = value => ranks.includes(value) ? ranks.indexOf(value) : ranks.length;
      order = cmp(rank(x.value), rank(y.value)) || cmp(x.value, y.value);
    }
    if (order) return order;
  }
  return 0;
}
function mavenTest(version, rule) {
  rule = rule.replace(/\s/g, '');
  if (!rule || !/^[[(]/.test(rule)) return !/[[\](),<>|]/.test(rule);
  const ranges = rule.match(/[[(][^[\]()]*[\])]/g) || [];
  if (ranges.join(',') !== rule) return false;
  let found = false;
  for (const range of ranges) {
    const parts = range.slice(1, -1).split(',');
    if (parts.length === 1) {
      if (range[0] !== '[' || !range.endsWith(']') || !parts[0]) return false;
      found ||= !mavenCompare(version, parts[0]); continue;
    }
    if (parts.length !== 2) return false;
    const [lo, hi] = parts;
    const lc = lo ? mavenCompare(version, lo) : 1, hc = hi ? mavenCompare(version, hi) : -1;
    found ||= (lc > 0 || (!lc && range[0] === '[')) && (hc < 0 || (!hc && range.endsWith(']')));
  }
  return found;
}
function satisfies(version, { rule, syntax }) {
  if (rule === '*' || rule === '') return true;
  if (!version || version.includes('$' + '{')) return false;
  return syntax === 'maven' ? mavenTest(version, rule) : fabricTest(version, rule);
}
module.exports = { satisfies };
