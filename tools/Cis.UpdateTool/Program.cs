using Cis.UpdateTool;

// The publisher's side of a Cis app's automatic updates (Cis.Updates).
//
//   cis-update keygen KEY.pem
//       Makes a signing key (ECDSA P-384) and writes it to KEY.pem, readable by you alone; prints the public key, which
//       the app carries in its code (UpdateOptions.TrustedKeys = [UpdatePublicKey.Parse("…")]). Keep KEY.pem out of the
//       repository: in a password manager, or your CI's secrets (then give it as --key-env).
//
//   cis-update public-key (--key KEY.pem | --key-env NAME)
//       Prints the public key of a signing key.
//
//   cis-update release FEED.json --address URL --app ID --version VERSION (--key KEY.pem | --key-env NAME)...
//                      --archive PLATFORM=FILE... [--url PLATFORM=URL]... [--minimum-os PLATFORM=VERSION]...
//                      [--notes FILE] [--published TIME|now] [--expires TIME | --expires-in DAYS | --no-expiry]
//                      [--trust PUBLIC-KEY]...
//       Adds a release (or replaces the one of that version) to the signed feed FEED.json, made if it isn't there, and
//       signs it again with each key. Each archive's length and SHA-256 are read from FILE; its address is FILE's name
//       beside the feed unless --url gives one. URL is where the feed will be served (archive addresses are written
//       relative to it). An existing feed is read only if it is signed by one of the keys or a --trust key.
//
//   cis-update sign FEED-JSON --out FEED.json (--key KEY.pem | --key-env NAME)...
//       Signs a feed written by hand (UpdateFeed's JSON) as it is, byte for byte.
//
//   cis-update verify FEED.json --address URL --trust PUBLIC-KEY... [--archive PLATFORM=FILE]... [--version VERSION]
//       Checks the feed as an app trusting those keys would, prints its releases, and checks each archive given against
//       the newest release (or VERSION). PUBLIC-KEY is the key's base64 or a file holding it (base64 or PEM).
//
//   cis-update show FEED.json
//       Prints the feed's JSON, signed or not, without checking it.
//
// A macOS archive is the app bundle zipped with its folder: ditto -c -k --keepParent "Notes.app" Notes-1.4.0.zip
// (ditto keeps the symbolic links and the code signatures that live in extended attributes). A Linux archive is the
// app's folder (the one dotnet publish -r linux-* writes, with its cis-app.json) in a gzip-compressed tar archive:
// tar -czf Notes-1.4.0.tar.gz -C publish Notes (tar keeps the modes and the symbolic links). Exit code 0 is success,
// 1 a failure (said on stderr), 2 a wrong command line.

return Tool.Run(args, Console.Out, Console.Error);
