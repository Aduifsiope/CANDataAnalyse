namespace CanDataAnalyse.Core.CsvTemplates;

public enum CsvFileEncoding
{
    Utf8 = 0,
    Gbk = 1
}

public enum CsvTimestampFormat
{
    TimeOfDayIgnoreTrailingSegment = 0,
    RelativeNumber = 1,
    DateTimeText = 2,
    TimeOfDayText = 3,
    UnixTimestamp = 4
}

public enum CsvTimestampValueMode
{
    Timestamp = 0,
    Interval = 1
}

public enum CsvTimeUnit
{
    Seconds = 0,
    Milliseconds = 1,
    Microseconds = 2
}

public enum CsvCanIdFormat
{
    Hexadecimal = 0,
    Decimal = 1
}

public enum CsvDlcFormat
{
    DecimalOrHexadecimal = 0
}

public enum CsvDataFormat
{
    SingleColumnHexBytes = 0,
    MultipleColumnsHexBytes = 1
}

public enum CsvDataByteOrder
{
    AsWritten = 0,
    ReverseWholeFrame = 1
}
