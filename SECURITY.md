# Security policy

## Supported versions

EfTurso is in pre-release. Only the **latest published version** (alpha or beta) receives security fixes. If you are on an older one, update first and check whether the problem is still there.

## Reporting a vulnerability

**Please do not open a public issue, pull request or discussion for a security problem.**

Report it privately through GitHub: open the **Security** tab of the repository and choose **Report a vulnerability** (private vulnerability reporting). Only the maintainer can see the report.

If that option is not available to you, contact the maintainer, [@GCaringi](https://github.com/GCaringi), through the contact details on the GitHub profile, and say only that you have a security report; send the details once a private channel is agreed.

Please include:

- the version of `EfTurso` and `EfTurso.Client`, the .NET and EF Core versions;
- what the problem is and what an attacker could do with it;
- the smallest steps or code that reproduce it, and any logs (with tokens and database URLs removed).

## What to expect

This is a project maintained by one person, so these are commitments of good faith, not a service level:

- an acknowledgement of your report within **7 days**;
- an assessment (accepted, declined with the reason, or more information needed) within **14 days**;
- a fix or a mitigation as soon as it can be made and tested, with the time depending on the severity; you will be told how it is going at least every 14 days;
- a coordinated disclosure: the fix is published first, then the advisory, and you are credited by name or handle unless you prefer not to be.

## What counts as a security problem here

For example:

- an auth token, a database URL or other credential written to a log, an exception message or a diagnostic string (`DataSource`, `ToString`, connection string builder);
- the token sent over a plain `http` connection to a host that is not loopback;
- SQL built by the provider that lets a value from the application change the meaning of a statement (injection through a name, an identifier or a parameter);
- a response from the server that makes the client use unbounded memory or crash in a way that is not a clear exception;
- a way to make another user's request use a stream, token or result that is not theirs.

## Out of scope

- Vulnerabilities in Turso Cloud, libSQL or `sqld` themselves: report them to [Turso](https://turso.tech).
- Vulnerabilities in .NET or EF Core: report them to Microsoft.
- Problems that need an attacker who can already read the application's memory, configuration or environment variables, where the token is stored.
- Denial of service from an application that deliberately runs a very expensive query.
