import { hasDuplicateTopLevelMembers } from './duplicate-json-members';

describe('hasDuplicateTopLevelMembers', () => {
  it.each([
    ['an empty object', '{}'],
    ['unique members', '{"a":1,"b":2,"c":"x"}'],
    ['whitespace everywhere', ' {\n "a" : 1 ,\t"b" : [1, 2] } '],
    ['the same name nested one level down', '{"a":{"a":1,"b":2},"b":3}'],
    ['the same name in an array of objects', '{"list":[{"a":1},{"a":2}],"a":0}'],
    ['a VALUE equal to a member name', '{"a":"b","b":"a"}'],
    ['a string value containing quotes and braces', '{"a":"x\\"}{,\\"a\\":","b":1}'],
    ['an escaped backslash before a closing quote', '{"a":"\\\\","b":"\\\\"}'],
    ['names differing only by case', '{"token_use":1,"Token_use":2}'],
  ])('reports no duplicate for %s', (_label, json) => {
    JSON.parse(json); // the precondition: valid JSON
    expect(hasDuplicateTopLevelMembers(json)).toBe(false);
  });

  it.each([
    ['an adjacent duplicate', '{"a":1,"a":2}'],
    ['a distant duplicate', '{"a":1,"b":{"x":[1,{"a":3}]},"c":2,"a":4}'],
    ['a duplicate after a nested object', '{"a":{"b":1},"a":2}'],
    ['a duplicate after an array value', '{"a":[1,2],"a":[3]}'],
    ['a duplicate spelled with a unicode escape', '{"token_use":"service","token\\u005fuse":"user"}'],
    ['a duplicate with whitespace around the colon', '{"a" :1, "a"\n: 2}'],
    ['a duplicate after a string containing a comma and a brace', '{"x":"},{","a":1,"a":2}'],
  ])('reports a duplicate for %s', (_label, json) => {
    JSON.parse(json);
    expect(hasDuplicateTopLevelMembers(json)).toBe(true);
  });
});
