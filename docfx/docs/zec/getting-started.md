# Getting started

Please be advised of the following:

- 🚫🕵🏻 This code currently is not audited by an external security auditor, use it at your own risk.

## Nerdbank.Zcash

[![NuGet package](https://img.shields.io/nuget/v/Nerdbank.Zcash.svg)](https://nuget.org/packages/Nerdbank.Zcash)

* Parse and construct Zcash addresses, including transparent, shielded and unified addresses.
* Lightclient functionality.

[Learn more about this package.](https://github.com/nerdcash/Nerdbank.Cryptocurrencies/blob/main/src/Nerdbank.Zcash/README.md)

This project [sponsored in part](https://zfnd.org/wp-content/uploads/2023/04/Unified_Address_library_for_NET.pdf) by the 🛡️ [Zcash Foundation](https://twitter.com/ZcashFoundation).

## Features

- Full support for Unified Addresses (ZIP-316), including Revision 2 `zu`/`tu` encodings
- Post-quantum transparent receivers and `tu` addresses (ZIP-273)
- Lightwallet client functionality
- Receive via transparent, sapling and orchard pools
- Auto-shielding
- Spend from sapling and orchard pools
- Based on our own fork of the reputable and official librustzcash rust crate

## Real apps running on this library

- [eZcash](https://blog.nerdbank.net/ezcash-app/) - a Zcash wallet for Windows, Linux, macOS, iPhone and Android
- [Amber's Lip and Body Care](https://ambercosmetics.mysideoftheweb.com/) - an online merchant that accepts Zcash w/o any 3rd party payment processor
- [In-browser local app for creating and disecting UAs](https://zcash.nerdbank.net/)
