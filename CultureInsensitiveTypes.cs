using Meziantou.Analyzer.Annotations;

// An integer's default format is digits and '-' in every culture Humans supports (CultureCatalog),
// so MA0011/MA0076 flag only values whose text really changes with the member's culture
// (decimals, doubles, dates). peterdrier/Humans#2581
[assembly: CultureInsensitiveType(typeof(byte), isDefaultFormatCultureInsensitive: true)]
[assembly: CultureInsensitiveType(typeof(short), isDefaultFormatCultureInsensitive: true)]
[assembly: CultureInsensitiveType(typeof(int), isDefaultFormatCultureInsensitive: true)]
[assembly: CultureInsensitiveType(typeof(long), isDefaultFormatCultureInsensitive: true)]
