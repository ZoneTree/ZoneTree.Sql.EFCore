using Microsoft.EntityFrameworkCore.Query.Translations;
using Microsoft.EntityFrameworkCore.Query.Translations.Operators;
using Microsoft.EntityFrameworkCore.Query.Translations.Temporal;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class ScalarStore<TSuite> : BasicTypesQueryFixtureBase, ITestSqlLoggerFactory
{
    protected override string StoreName => typeof(TSuite).Name;
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
}

public sealed class ByteArrayTranslations(ScalarStore<ByteArrayTranslations> store)
    : ByteArrayTranslationsTestBase<ScalarStore<ByteArrayTranslations>>(store);

public sealed class EnumTranslations(ScalarStore<EnumTranslations> store)
    : EnumTranslationsTestBase<ScalarStore<EnumTranslations>>(store);

public sealed class GuidTranslations(ScalarStore<GuidTranslations> store)
    : GuidTranslationsTestBase<ScalarStore<GuidTranslations>>(store);

public sealed class MathTranslations(ScalarStore<MathTranslations> store)
    : MathTranslationsTestBase<ScalarStore<MathTranslations>>(store);

public sealed class MiscellaneousTranslations(ScalarStore<MiscellaneousTranslations> store)
    : MiscellaneousTranslationsRelationalTestBase<ScalarStore<MiscellaneousTranslations>>(store);

public sealed class StringTranslations(ScalarStore<StringTranslations> store)
    : StringTranslationsRelationalTestBase<ScalarStore<StringTranslations>>(store);

public sealed class DateOnlyTranslations(ScalarStore<DateOnlyTranslations> store)
    : DateOnlyTranslationsTestBase<ScalarStore<DateOnlyTranslations>>(store);

public sealed class DateTimeOffsetTranslations(ScalarStore<DateTimeOffsetTranslations> store)
    : DateTimeOffsetTranslationsTestBase<ScalarStore<DateTimeOffsetTranslations>>(store)
{
    // The local time zone can differ on the client and the server. Preserve
    // UTC and explicit offsets, and reject implicit local time in predicates.
    public override Task Now() => AssertTranslationFailed(base.Now);
#if NET11_0_OR_GREATER
    public override Task LocalDateTime() => AssertTranslationFailed(base.LocalDateTime);
    public override Task Ctor_DateTime() => AssertTranslationFailed(base.Ctor_DateTime);
#endif
}

public sealed class DateTimeTranslations(ScalarStore<DateTimeTranslations> store)
    : DateTimeTranslationsTestBase<ScalarStore<DateTimeTranslations>>(store);

public sealed class TimeOnlyTranslations(ScalarStore<TimeOnlyTranslations> store)
    : TimeOnlyTranslationsTestBase<ScalarStore<TimeOnlyTranslations>>(store);

public sealed class TimeSpanTranslations(ScalarStore<TimeSpanTranslations> store)
    : TimeSpanTranslationsTestBase<ScalarStore<TimeSpanTranslations>>(store);

public sealed class ArithmeticOperatorTranslations(ScalarStore<ArithmeticOperatorTranslations> store)
    : ArithmeticOperatorTranslationsTestBase<ScalarStore<ArithmeticOperatorTranslations>>(store);

public sealed class BitwiseOperatorTranslations(ScalarStore<BitwiseOperatorTranslations> store)
    : BitwiseOperatorTranslationsTestBase<ScalarStore<BitwiseOperatorTranslations>>(store);

public sealed class ComparisonOperatorTranslations(ScalarStore<ComparisonOperatorTranslations> store)
    : ComparisonOperatorTranslationsTestBase<ScalarStore<ComparisonOperatorTranslations>>(store);

public sealed class LogicalOperatorTranslations(ScalarStore<LogicalOperatorTranslations> store)
    : LogicalOperatorTranslationsTestBase<ScalarStore<LogicalOperatorTranslations>>(store);

public sealed class MiscellaneousOperatorTranslations(ScalarStore<MiscellaneousOperatorTranslations> store)
    : MiscellaneousOperatorTranslationsTestBase<ScalarStore<MiscellaneousOperatorTranslations>>(store);
