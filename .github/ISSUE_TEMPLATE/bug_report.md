---
name: Bug report
about: Report incorrect results, an exception or a provider regression
title: "[BUG] "
labels: bug
---

### What happened?

Describe the actual result and what you expected.

### Reproduction

Include a minimal model, the LINQ query or migration, and enough data to reproduce the issue. Include generated SQL from `ToQueryString()` and the exception if available. Remove credentials and private data.

### Environment

- .NET and EF Core versions
- Provider and ZoneTree.Sql driver versions
- Operating system and architecture
- Storage mode (memory, directory, single file or server)
- Native queries enabled or disabled
