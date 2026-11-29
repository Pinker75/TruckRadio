"""Restricted reader for upstream data notation. No JS engine/eval/imports/calls.

Grammar: literal var declarations and exactly cities=cities.concat(identifier).
Comments, quoted/unquoted object keys and trailing commas are supported.
"""
import json
import math
import re
from dataclasses import dataclass


class DataError(ValueError):
    pass


@dataclass
class Token:
    kind: str
    value: object
    line: int


def tokens(text):
    if len(text) > 10_000_000:
        raise DataError('Input exceeds 10 MB character limit')
    i, line = 0, 1
    while i < len(text):
        c = text[i]
        if c.isspace() or c == '\ufeff':
            line += c == '\n'
            i += 1
        elif text.startswith('//', i):
            end = text.find('\n', i)
            i = len(text) if end < 0 else end
        elif text.startswith('/*', i):
            end = text.find('*/', i + 2)
            if end < 0:
                raise DataError(f'Unclosed comment at {line}')
            line += text[i:end + 2].count('\n')
            i = end + 2
        elif c in "\"'":
            start_line, quote, value = line, c, []
            i += 1
            while i < len(text) and text[i] != quote:
                if text[i] in '\r\n':
                    raise DataError(f'Unescaped newline at {line}')
                if text[i] != '\\':
                    value.append(text[i])
                    i += 1
                    continue
                i += 1
                if i >= len(text):
                    raise DataError('Unclosed string escape')
                esc = text[i]
                simple = {'n': '\n', 'r': '\r', 't': '\t', 'b': '\b', 'f': '\f',
                          'v': '\v', '\\': '\\', '"': '"', "'": "'", '/': '/'}
                if esc in simple:
                    value.append(simple[esc])
                    i += 1
                elif esc in ('x', 'u'):
                    n = 2 if esc == 'x' else 4
                    digits = text[i + 1:i + 1 + n]
                    if len(digits) != n or not re.fullmatch('[0-9a-fA-F]+', digits):
                        raise DataError('Invalid hex escape')
                    value.append(chr(int(digits, 16)))
                    i += n + 1
                else:
                    raise DataError(f'Unsupported escape \\{esc} at {line}')
            if i >= len(text):
                raise DataError('Unclosed string')
            joined = ''.join(value)
            try:
                joined = joined.encode('utf-16', 'surrogatepass').decode('utf-16')
            except UnicodeError as exc:
                raise DataError('Unpaired Unicode surrogate') from exc
            yield Token('string', joined, start_line)
            i += 1
        elif c in '{}[]():;,.=':
            yield Token(c, c, line)
            i += 1
        elif (m := re.match(r'-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?', text[i:])):
            raw = m.group()
            value = json.loads(raw)
            if isinstance(value, float) and not math.isfinite(value):
                raise DataError('Nonfinite number')
            yield Token('number', value, line)
            i += len(raw)
        elif (m := re.match(r'[A-Za-z_$][A-Za-z0-9_$]*', text[i:])):
            yield Token('identifier', m.group(), line)
            i += len(m.group())
        else:
            raise DataError(f'Unsupported character {c!r} at line {line}')
    yield Token('eof', None, line)


class Reader:
    def __init__(self, text):
        self.iterator = iter(tokens(text))
        self.current = next(self.iterator)
        self.last_line = 1

    def take(self, kind, value=None):
        t = self.current
        if t.kind != kind or (value is not None and t.value != value):
            raise DataError(f'Expected {kind} {value!r}, got {t.kind} {t.value!r} at {t.line}')
        if kind != 'eof':
            self.last_line = t.line
            self.current = next(self.iterator)
        return t

    def literal(self, depth=0):
        if depth > 64:
            raise DataError('Data nesting exceeds 64')
        t = self.current
        if t.kind in ('string', 'number'):
            return self.take(t.kind).value
        if t.kind == 'identifier' and t.value in ('true', 'false', 'null'):
            self.take('identifier')
            return {'true': True, 'false': False, 'null': None}[t.value]
        if t.kind == '[':
            self.take('[')
            result = []
            while self.current.kind != ']':
                result.append(self.literal(depth + 1))
                if self.current.kind != ',':
                    break
                self.take(',')
            self.take(']')
            return result
        if t.kind == '{':
            self.take('{')
            result = {}
            while self.current.kind != '}':
                key = self.current
                if key.kind not in ('identifier', 'string'):
                    raise DataError('Unsupported object key')
                self.take(key.kind)
                if key.value in result or key.value in ('__proto__', 'prototype', 'constructor'):
                    raise DataError(f'Duplicate/reserved object key: {key.value}')
                self.take(':')
                result[key.value] = self.literal(depth + 1)
                if self.current.kind != ',':
                    break
                self.take(',')
            self.take('}')
            return result
        raise DataError(f'Not a literal: {t.value!r} at {t.line}')

    def read(self):
        declarations, environment, lines, merges = {}, {}, {}, []
        while self.current.kind != 'eof':
            if self.current.value == 'var':
                self.take('identifier', 'var')
                name = self.take('identifier')
                if name.value not in ('stations', 'country_properties', 'city_properties', 'cities') and not name.value.startswith('cities_'):
                    raise DataError(f'Unknown declaration {name.value}')
                if name.value in declarations:
                    raise DataError('Repeated declaration')
                self.take('=')
                value = self.literal()
                declarations[name.value] = environment[name.value] = value
                lines[name.value] = name.line
            else:
                self.take('identifier', 'cities')
                self.take('=')
                self.take('identifier', 'cities')
                self.take('.')
                self.take('identifier', 'concat')
                self.take('(')
                source = self.take('identifier').value
                self.take(')')
                if source == 'cities' or source in merges or not source.startswith('cities_'):
                    raise DataError('Unsupported repeated or recursive merge')
                if not isinstance(environment.get('cities'), list) or not isinstance(environment.get(source), list):
                    raise DataError('concat operands must be declared arrays')
                environment['cities'] = environment['cities'] + environment[source]
                merges.append(source)
            if self.current.kind == ';':
                self.take(';')
            elif self.current.kind != 'eof' and self.current.line <= self.last_line:
                raise DataError('Expected semicolon or newline between statements')
        return {'declarations': declarations, 'lines': lines, 'merges': merges, 'environment': environment}


def read(text):
    return Reader(text).read()
