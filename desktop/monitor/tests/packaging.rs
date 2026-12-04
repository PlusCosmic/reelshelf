use std::fs;
use std::path::PathBuf;

#[test]
fn info_plist_bundle_identifier_matches_keychain_service() {
    let plist_path = PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("packaging")
        .join("Info.plist");
    let plist = fs::read_to_string(&plist_path).expect("read desktop/monitor/packaging/Info.plist");

    let key = "<key>CFBundleIdentifier</key>";
    let after_key = plist
        .split_once(key)
        .expect("Info.plist must declare CFBundleIdentifier")
        .1;
    let value = after_key
        .split_once("<string>")
        .expect("CFBundleIdentifier string opening tag")
        .1
        .split_once("</string>")
        .expect("CFBundleIdentifier string closing tag")
        .0
        .trim();

    assert_eq!(
        value,
        reelshelf_monitor::secrets::SERVICE,
        "CFBundleIdentifier must stay aligned with secrets::SERVICE (macOS keys Keychain access on it)"
    );
}
