#!/usr/bin/env node
// Fails when the modules of a web client import each other in a circle.
// Usage: node ci/import-cycles.mjs <source directory>
//
// Only relative imports count; packages cannot form a circle with the client.
// Type-only imports count too: a circle of types still ties the parts together.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';

const root = resolve(process.argv[2] ?? 'src');
const extensions = ['.ts', '.tsx'];

function files(directory) {
  return readdirSync(directory).flatMap((name) => {
    const path = join(directory, name);
    if (statSync(path).isDirectory()) return files(path);
    return extensions.some((extension) => name.endsWith(extension)) && !name.endsWith('.d.ts')
      ? [path]
      : [];
  });
}

function target(from, specifier) {
  const base = resolve(dirname(from), specifier);
  const candidates = [
    base,
    ...extensions.map((extension) => base + extension),
    ...extensions.map((extension) => join(base, 'index' + extension)),
  ];
  return candidates.find((path) => existsSync(path) && statSync(path).isFile());
}

// import … from './x', export … from './x', import './x', import('./x')
const pattern = /(?:\bfrom\s*|\bimport\s*\(?\s*)['"](\.{1,2}\/[^'"]*)['"]/g;

const graph = new Map();
for (const file of files(root)) {
  if (/\.test\.tsx?$/.test(file)) continue;
  const source = readFileSync(file, 'utf8').replace(/\/\*[\s\S]*?\*\/|\/\/.*$/gm, '');
  const edges = new Set();
  for (const match of source.matchAll(pattern)) {
    const path = target(file, match[1]);
    if (path) edges.add(path);
  }
  graph.set(file, [...edges]);
}

// Depth-first search; a grey module reached again closes a circle.
const state = new Map();
const stack = [];
const circles = [];
function visit(file) {
  state.set(file, 'grey');
  stack.push(file);
  for (const next of graph.get(file) ?? []) {
    if (!graph.has(next)) continue;
    if (state.get(next) === 'grey') circles.push([...stack.slice(stack.indexOf(next)), next]);
    else if (!state.has(next)) visit(next);
  }
  stack.pop();
  state.set(file, 'black');
}
for (const file of graph.keys()) if (!state.has(file)) visit(file);

const name = (path) => relative(root, path);
if (circles.length > 0) {
  for (const circle of circles) console.error('circle: ' + circle.map(name).join(' -> '));
  process.exit(1);
}
console.log(`ok    no import circle among ${graph.size} modules`);
