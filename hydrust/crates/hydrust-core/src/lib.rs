#![no_std]
#![forbid(unsafe_code)]
//! Hardware-neutral link and supervision primitives. No direct hardware I/O.
pub mod wire;
pub mod supervision;
pub mod handshake;
pub mod measurement;
pub mod motion_target;
pub mod clock_sync;
pub mod transport;
pub mod auth_session;
pub mod portable;
pub mod session_veto;
pub mod link_supervision;
pub mod virtual_device;
pub mod local_tracker;
pub mod allocator;
pub mod output_guard;
pub mod budget;
pub mod capability_page;
pub mod inventory;
