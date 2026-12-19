// Writes the types of the Client API from its published description, so that a difference between
// server and client breaks the build.
//   npm run api-types          writes src/protocol/generated.ts
//   npm run api-types:check    fails if it would change
import { readFileSync, writeFileSync } from 'node:fs';
import { format, resolveConfig } from 'prettier';

const source = new URL('../../../doc/api/client-openapi-v1.json', import.meta.url);
const target = new URL('../src/protocol/generated.ts', import.meta.url);

const simple = { string: 'string', integer: 'number', boolean: 'boolean', null: 'null' };

function typeOf(schema) {
  if (Object.keys(schema).every((key) => key === 'description')) {
    return 'unknown'; // Any JSON, for example in the format of a provider.
  }
  if (schema.$ref) {
    return schema.$ref.split('/').at(-1);
  }
  if (schema.enum) {
    return schema.enum.map((value) => JSON.stringify(value)).join(' | ');
  }
  if (schema.oneOf) {
    return schema.oneOf.map(typeOf).join(' | ');
  }
  if (schema.additionalProperties) {
    return `Record<string, ${typeOf(schema.additionalProperties)}>`;
  }
  if (schema.type === 'array') {
    return `(${typeOf(schema.items)})[]`;
  }
  const types = [schema.type]
    .flat()
    .map((type) => (type === 'array' ? `(${typeOf(schema.items)})[]` : simple[type]));
  if (types.length === 0 || types.includes(undefined)) {
    throw new Error(`Not supported, extend this script: ${JSON.stringify(schema)}`);
  }
  return types.join(' | ');
}

const comment = (text) => (text ? `/** ${text} */\n` : '');
const describe = (schema) =>
  schema.description ?? schema.oneOf?.find((one) => one.description)?.description;

function declaration([name, schema]) {
  if (schema.type !== 'object') {
    return `${comment(schema.description)}export type ${name} = ${typeOf(schema)};`;
  }
  const fields = Object.entries(schema.properties).map(
    ([field, value]) =>
      `${comment(describe(value))}${field}${schema.required?.includes(field) ? '' : '?'}: ${typeOf(value)};`,
  );
  return `${comment(schema.description)}export interface ${name} {\n${fields.join('\n')}\n}`;
}

const { components } = JSON.parse(readFileSync(source, 'utf8'));
const text = await format(
  [
    '// Written by scripts/api-types.mjs from doc/api/client-openapi-v1.json. Do not change it by hand.',
    ...Object.entries(components.schemas).map(declaration),
  ].join('\n\n'),
  { ...(await resolveConfig(target)), parser: 'typescript' },
);

if (!process.argv.includes('--check')) {
  writeFileSync(target, text);
} else if (readFileSync(target, 'utf8').replaceAll('\r\n', '\n') !== text) {
  console.error('src/protocol/generated.ts does not fit the API description: npm run api-types');
  process.exit(1);
}
