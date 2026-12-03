fn main() -> Result<(), Box<dyn std::error::Error>> {
    println!("cargo:rerun-if-changed=../protocol/rook/v1/launcher.proto");
    tonic_prost_build::configure()
        .build_server(true)
        .build_client(false)
        .compile_protos(
            &["../protocol/rook/v1/launcher.proto"],
            &["../protocol"],
        )?;
    Ok(())
}
