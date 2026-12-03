use std::fs;
use std::path::PathBuf;

#[test]
fn appx_manifest_preserves_partner_center_product_identity() {
    let manifest_path = PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("..")
        .join("package")
        .join("Package.appxmanifest");
    let manifest = fs::read_to_string(&manifest_path).expect("read desktop/package/Package.appxmanifest");

    assert!(
        manifest.contains(r#"Name="Reelshelf.Reelshelf""#),
        "Package Identity Name must stay Reelshelf.Reelshelf"
    );
    assert!(
        manifest.contains(r#"<Application Id="ReelshelfUploader" Executable="Reelshelf.exe""#),
        "Application Id and Executable must stay ReelshelfUploader / Reelshelf.exe"
    );
    assert!(
        manifest.contains(r#"TaskId="ReelshelfUploaderStartup""#),
        "StartupTask TaskId must stay ReelshelfUploaderStartup"
    );
    assert!(
        manifest.contains(r#"<uap3:Protocol Name="reelshelf-app""#),
        "Protocol activation name must stay reelshelf-app"
    );
    assert_eq!(
        reelshelf_app::links::STORE_PRODUCT_ID,
        "9PC7WVJ4H5MD",
        "Store product ID must stay Partner Center's reserved ID"
    );
}
