import { buildCsv } from './csv.util';

describe('buildCsv', () => {
  it('quotes every field of the header and rows', () => {
    expect(buildCsv(['Name', 'Value'], [['alpha', 42]])).toBe('"Name","Value"\n"alpha","42"');
  });

  it('keeps commas inside one quoted field', () => {
    expect(buildCsv(['Name'], [['Sonarr, Main']])).toBe('"Name"\n"Sonarr, Main"');
  });

  it('doubles every quote inside a quoted field', () => {
    expect(buildCsv(['Name'], [['Say "hi" now']])).toBe('"Name"\n"Say ""hi"" now"');
  });

  it('keeps line breaks inside one quoted field', () => {
    expect(buildCsv(['Message'], [['line one\nline two']])).toBe('"Message"\n"line one\nline two"');
  });

  it('writes null and undefined as empty quoted fields', () => {
    expect(buildCsv(['A', 'B', 'C'], [[null, undefined, 'x']])).toBe('"A","B","C"\n"","","x"');
  });

  it.each(['=', '+', '-', '@', '\t', '\r'])(
    'prefixes a string starting with %j with a quote before quoting',
    (lead) => {
      expect(buildCsv(['Value'], [[`${lead}1+1`]])).toBe(`"Value"\n"'${lead}1+1"`);
    },
  );

  it('control: keeps formula characters in the middle of a string', () => {
    expect(buildCsv(['Value'], [['a=b+c-d@e\tf\rg']])).toBe('"Value"\n"a=b+c-d@e\tf\rg"');
  });

  it('control: keeps the sign of a negative number', () => {
    expect(buildCsv(['Value'], [[-5]])).toBe('"Value"\n"-5"');
  });

  it('control: leaves header names unprefixed', () => {
    expect(buildCsv(['=Header'], [['value']])).toBe('"=Header"\n"value"');
  });
});
