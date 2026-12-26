//! FrameRAM native core.
//!
//! The first migration step intentionally contains only deterministic policy logic.
//! It does not open, trim, suspend, or terminate Windows processes. C# remains the
//! authority for process identity verification and all Windows API operations until
//! the FFI contract is integrated and parity-tested.

/// Process category values mirror RamTune.Models.ProcessCategory.
pub const CATEGORY_SYSTEM: u32 = 0;
pub const CATEGORY_GAME: u32 = 1;
pub const CATEGORY_FOREGROUND: u32 = 2;
pub const CATEGORY_BACKGROUND: u32 = 3;

/// Keep this in sync with ProcessSafetyPolicy.MinSingleTrimBytes.
pub const MIN_SINGLE_TRIM_BYTES: u64 = 24 * 1024 * 1024;

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct ProcessPolicyInput {
    pub category: u32,
    pub pid: u32,
    pub start_time_utc_ticks: i64,
    pub working_set_bytes: u64,
    pub is_excluded: u8,
    pub identity_verified: u8,
    pub is_critical: u8,
}

/// Returns 1 only when a process is eligible for working-set trimming.
///
/// This function is deliberately fail-closed. It trusts the caller only for the
/// already-verified identity flag; the native core does not independently inspect
/// Windows processes in this initial migration stage.
#[no_mangle]
pub extern "C" fn frameram_can_trim(input: *const ProcessPolicyInput) -> u8 {
    if input.is_null() {
        return 0;
    }

    // The pointer is provided by the in-process C# caller through the documented
    // repr(C) contract. Null is rejected above; this function never stores it.
    let policy = unsafe { &*input };

    let valid_identity = policy.pid > 4
        && policy.start_time_utc_ticks > 0
        && policy.identity_verified == 1;
    let eligible_category = policy.category == CATEGORY_BACKGROUND;

    u8::from(
        valid_identity
            && eligible_category
            && policy.is_excluded == 0
            && policy.is_critical == 0
            && policy.working_set_bytes >= MIN_SINGLE_TRIM_BYTES,
    )
}

/// Returns the ABI version expected by the managed P/Invoke layer.
#[no_mangle]
pub extern "C" fn frameram_core_abi_version() -> u32 {
    1
}

#[cfg(test)]
mod tests {
    use super::*;

    fn valid_background() -> ProcessPolicyInput {
        ProcessPolicyInput {
            category: CATEGORY_BACKGROUND,
            pid: 1234,
            start_time_utc_ticks: 638000000000000000,
            working_set_bytes: MIN_SINGLE_TRIM_BYTES,
            is_excluded: 0,
            identity_verified: 1,
            is_critical: 0,
        }
    }

    #[test]
    fn allows_verified_background_process() {
        let input = valid_background();
        assert_eq!(frameram_can_trim(&input), 1);
    }

    #[test]
    fn rejects_null_input() {
        assert_eq!(frameram_can_trim(std::ptr::null()), 0);
    }

    #[test]
    fn rejects_unverified_or_invalid_identity() {
        let mut input = valid_background();
        input.identity_verified = 0;
        assert_eq!(frameram_can_trim(&input), 0);

        input = valid_background();
        input.pid = 4;
        assert_eq!(frameram_can_trim(&input), 0);

        input = valid_background();
        input.start_time_utc_ticks = 0;
        assert_eq!(frameram_can_trim(&input), 0);
    }

    #[test]
    fn rejects_non_background_or_protected_processes() {
        let mut input = valid_background();
        input.category = CATEGORY_GAME;
        assert_eq!(frameram_can_trim(&input), 0);

        input = valid_background();
        input.is_critical = 1;
        assert_eq!(frameram_can_trim(&input), 0);

        input = valid_background();
        input.is_excluded = 1;
        assert_eq!(frameram_can_trim(&input), 0);
    }

    #[test]
    fn rejects_small_working_sets() {
        let mut input = valid_background();
        input.working_set_bytes = MIN_SINGLE_TRIM_BYTES - 1;
        assert_eq!(frameram_can_trim(&input), 0);
    }

    #[test]
    fn exports_stable_abi_version() {
        assert_eq!(frameram_core_abi_version(), 1);
    }
}
