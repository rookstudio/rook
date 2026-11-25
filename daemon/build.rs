fn main() -> Result<(), Box<dyn std::error::Error>> {
    println!("cargo:rerun-if-changed=../protocol/relauncher/v1/launcher.proto");
    tonic_prost_build::configure()
        .build_server(true)
        .build_client(false)
        .compile_protos(
            &["../protocol/relauncher/v1/launcher.proto"],
            &["../protocol"],
        )?;
    Ok(())
}
