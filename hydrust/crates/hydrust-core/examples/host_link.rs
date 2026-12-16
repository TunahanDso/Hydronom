use hydrust_core::{wire::{self, Frame, Kind, MAX_FRAME}, supervision::{LinkMonitor, State}};
fn main() {
    let mut monitor = LinkMonitor::new(100).expect("valid deadline");
    let mut buffer = [0; MAX_FRAME];
    let n = wire::encode(Frame { kind: Kind::Heartbeat, sequence: 1, payload: &[] }, &mut buffer).unwrap();
    let frame = wire::decode(&buffer[..n]).unwrap();
    monitor.heartbeat(frame.sequence, 0).unwrap();
    assert_eq!(monitor.state(), State::Healthy);
    monitor.tick(100);
    println!("Host-only simulation: {:?}", monitor.state());
}
