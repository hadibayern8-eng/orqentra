/**
 * Does this JSON OBJECT text declare the same top-level member name twice?
 *
 * JSON.parse keeps the LAST duplicate silently, so `{"token_use":"user","token_use":"service"}`
 * parses as a service token while a different parser would read a user token. RFC 7519 §4 lets a JWT
 * parser either reject duplicate claim names or take the lexically last one; this boundary rejects,
 * so no claim can mean one thing here and another thing anywhere else.
 *
 * The caller must already have established that `json` is valid JSON whose top level is an object —
 * this scanner only walks it, it does not validate it. Member names are compared DECODED, so
 * `"token_use"` and `"token_use"` are the same name, exactly as JSON.parse would treat them.
 */
export function hasDuplicateTopLevelMembers(json: string): boolean {
  const seen = new Set<string>();
  let depth = 0;
  // The last structural character seen at depth 1. A string that follows '{' or ',' there is a
  // member NAME; any other string at depth 1 is a member VALUE.
  let previous = '';

  let i = 0;
  while (i < json.length) {
    const c = json[i];

    if (c === '"') {
      const end = endOfString(json, i);
      if (depth === 1) {
        if (previous === '{' || previous === ',') {
          const name = JSON.parse(json.slice(i, end + 1)) as string;
          if (seen.has(name)) {
            return true;
          }
          seen.add(name);
        }
        previous = '"';
      }
      i = end + 1;
      continue;
    }

    if (c === '{' || c === '[') {
      depth += 1;
      if (depth === 1) {
        previous = c;
      }
    } else if (c === '}' || c === ']') {
      depth -= 1;
      if (depth === 1) {
        previous = c;
      }
    } else if (depth === 1 && !isJsonWhitespace(c)) {
      previous = c;
    }
    i += 1;
  }

  return false;
}

/** Index of the closing quote of the string literal that opens at `start`. */
function endOfString(json: string, start: number): number {
  let i = start + 1;
  while (i < json.length) {
    const c = json[i];
    if (c === '\\') {
      i += 2;
      continue;
    }
    if (c === '"') {
      return i;
    }
    i += 1;
  }
  return json.length - 1;
}

function isJsonWhitespace(c: string): boolean {
  return c === ' ' || c === '\t' || c === '\n' || c === '\r';
}
