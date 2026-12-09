# Console sign-in with Active Directory and Microsoft Entra ID

From build 1.1.1.113 people can sign in to the Zentriq console with their **Active Directory** account (LDAP / LDAPS)
or with **Microsoft Entra ID** (single sign-on, *Sign In With Microsoft*). Directory groups are mapped to Zentriq
roles. **Local Zentriq accounts** (e-mail and password, two-step verification, password reset by e-mail) keep working.

Console: *Users, Roles & Groups › Sign-in* (permission *users.manage*).

## Active Directory (LDAP / LDAPS)

| Setting | |
|---|---|
| Domain controller or domain | DNS name (or address) of a DC or of the domain |
| Port / LDAPS | 636 with TLS (recommended; the DC's certificate is checked) or 389 with Kerberos / NTLM signing and sealing |
| Domain for plain user names | `CONTOSO` or `contoso.com`: *jane* signs in as `CONTOSO\jane` |
| Search base | where accounts and groups are read (empty: the whole domain) |
| Create the account at the first sign-in | for members of mapped groups |

* Zentriq binds **as the person** with the password they typed (no service account is stored). An empty password is
  refused before anything is sent (it would be an anonymous bind).
* Groups are read with nesting (`member:1.2.840.113556.1.4.1941:`), by distinguished name.
* Disabled AD accounts cannot sign in; failed passwords count towards the Zentriq lockout.
* **Test with an account** (Sign-in tab) signs in without changing anything and lists the person's groups with a
  *Map to a Role* button.
* On the sign-in page the person enters `DOMAIN\name`, `name@domain` or `name` with their password in the same form as
  Zentriq accounts (from build 166 there is no separate *Directory Account* choice): a name that is not a Zentriq account
  is tried in Active Directory. Accounts that already sign in with Active Directory are recognised by their e-mail address too.
* Zentriq two-step verification applies to directory accounts like local ones (and *MFA required* too).

## SSO Login: Windows single sign-on (build 166)

With **SSO Login** ticked (Sign-in tab, under Active Directory), the sign-in page shows an **SSO Login** button. People on
domain computers click it and are signed in with their **Windows login**, without typing a password:

1. The browser authenticates to the Zentriq server with **Kerberos** (NTLM when Kerberos is not possible) — HTTP
   Negotiate on `/api/v1/auth/sso/windows`.
2. Zentriq reads the person's account from Active Directory by its SID, with the **Zentriq server's own computer account**
   (no stored account or password), checks that it is enabled and reads its groups (nested) — the same as a sign-in with
   the AD password: group mappings, roles and Zentriq groups, *Create the account at the first sign-in*, lockout and access
   rules (expiry, hours, networks).
3. Accounts with Zentriq two-step verification enter their code on the sign-in page; *MFA required* applies as usual.

Requirements:

* The Zentriq server is a member of the domain (its computer account reads the directory) and Active Directory sign-in is
  set up (domain controller, port).
* Browsers send the Windows login only to sites in the **Local intranet** zone: add the console's address by Group Policy
  (*Site to Zone Assignment List*, value 1), or for Edge and Chrome the policy *AuthServerAllowlist* (for example
  `zentriq.contoso.com`).
* Kerberos for an address other than the server's own name (a DNS alias): register its SPN for the server's computer
  account — `setspn -S HTTP/zentriq.contoso.com ZENTRIQSRV$`. Without it, NTLM is used.
* A computer outside the domain, a local Windows account or a browser that does not answer shows *SSO Login did not work on
  this computer* with the reasons and a link back to the sign-in page (user name and password keep working).

Audit: `auth.login` with method `windows` (success or the reason it failed). API: `GET /api/v1/auth/sso/windows`,
`POST /api/v1/auth/sso/mfa` (the code after SSO Login); `GET /auth/options` returns `windowsSso`; `PUT /auth/sign-in/ldap`
takes `windowsSso`. Tests: unit tests (domain SIDs) and the Windows acceptance test T113 (offered when on, Negotiate asked,
the runner's Windows account looked up, a clear message when the directory cannot be read, turned off).

## Microsoft Entra ID (OpenID Connect)

1. Entra admin center › *App registrations › New registration*, single tenant, platform **Web**, redirect URI as shown
   on the Sign-in tab: `https://<console address>/api/v1/auth/oidc/callback` (one per address you use).
2. *Token configuration › Add groups claim* (security groups, group ID) — or define **app roles** and assign them.
3. *Certificates & secrets › New client secret*; enter its value with the Directory (tenant) ID and the
   Application (client) ID.
4. People in more than 200 groups: add the Microsoft Graph **application** permission `GroupMember.Read.All` (admin
   consent) so Zentriq can read their groups.

* The sign-in page shows **Sign In With Microsoft**. Zentriq uses the authorization code flow with PKCE, a state
  value bound to the browser and a nonce; the ID token's RS256 signature (the tenant's published keys), issuer,
  tenant, audience and lifetime are checked. Only accounts of the configured tenant are accepted.
* Multi-factor authentication is Entra ID's (Conditional Access, security defaults); Zentriq does not ask for its own code.

## Groups and roles

* *Directory Groups and Roles* maps an AD group (distinguished name) or an Entra group (object ID) or app role
  (value) to a Zentriq role. Members get the role at every sign-in; when they leave the group they lose it at their
  next sign-in, and when a mapping is removed the role is taken away from everyone who had it through directory
  groups at once (their sessions reload their permissions).
* A directory group can also be mapped to a **Zentriq group** (build 136): members get that group's roles **and its
  data scope** at every sign-in, and lose them at their next sign-in after leaving the directory group. Removing the
  mapping takes the group away from them at once. The group's *Directory groups* column shows the mapping.
* Roles given in Zentriq (directly or through a Zentriq group) add to the directory roles.
* A directory user without any role cannot sign in. Users who are not in a mapped group are not created.
* A directory account is never linked to a **local** account with the same e-mail address (the sign-in is refused
  with an explanation); an administrator can delete the local account so the directory account is created.
* *Users* shows how each person signs in (Local, Active Directory, Microsoft) and the roles from directory groups.

## Audit

`auth.login` (with the method `local`, `ldap` or `entra`, and the reason of failures), `user.create` for accounts
created at the first sign-in, `auth.signin.ldap`, `auth.signin.entra`, `auth.signin.test`, `auth.signin.mapping`,
`auth.signin.mapping_removed`.

## API

`GET /api/v1/auth/options` (anonymous: which methods are on), `POST /auth/login` (`directory: true` for an AD
account), `GET /auth/oidc/start`, `GET /auth/oidc/callback`; with *users.manage*: `GET /auth/sign-in`,
`PUT /auth/sign-in/ldap`, `PUT /auth/sign-in/entra`, `POST /auth/sign-in/ldap/test`, `POST /auth/sign-in/mappings`,
`DELETE /auth/sign-in/mappings/{id}`.

## Tests

Unit tests (LDAP filter escaping and user names, no anonymous bind, ID token checks: signature with a foreign key,
nonce, tenant, audience, refused code, PKCE), PostgreSQL test (account created for a mapped group, roles replaced at
each sign-in and removed when the person left, no account without a mapped group, local account not taken over) and
the Windows acceptance test T91. First released in build 1.1.1.113.

## When the connection test fails

The test tells the causes apart:

| Message | What to do |
|---|---|
| *the port does not answer* | Name resolution, DC down or a firewall: TCP 389 (LDAP) or 636 (LDAPS) must be open from the Zentriq server to the DC. |
| *Port 389 answers, but it is plain LDAP and LDAPS was chosen* | Untick LDAPS (389 is signed and sealed with Kerberos / NTLM, no certificate needed) or use 636. Changing the port now changes the LDAPS tick with it. |
| *the domain controller did not start TLS: it has no certificate for LDAPS* | The DC has no LDAPS certificate (install one from your CA, e.g. AD Certificate Services, with Server Authentication for the DC's name), or use LDAP on 389 meanwhile. |
| *the domain controller's certificate … is not trusted by this server* | Import the issuing CA certificate into *Local Computer › Trusted Root Certification Authorities* on the Zentriq server, or untick *Check the domain controller's certificate*. |
| *the certificate is for X, not Y* | Connect with the name on the DC's certificate (or enter it as the DC name when connecting by IP address). |
| *rejected the user name or password* | Use DOMAIN\user or user@domain and the account's current password. |

Saving refuses LDAPS on 389/3268 and LDAP on 636/3269.
