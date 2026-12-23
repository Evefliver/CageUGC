'use strict';

const STEP_DELAY_MS = 300;
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

function pacedInputs(submit, clock = performance, wait = sleep) {
  let next = 0;
  return async (...args) => {
    const remaining = next - clock.now();
    if (remaining > 0) await wait(remaining);
    try { return await submit(...args); }
    finally { next = clock.now() + STEP_DELAY_MS; }
  };
}

async function verifyOnceAgain(probe, reportRetry, wait = sleep) {
  try { return await probe(false); }
  catch (error) {
    reportRetry(error);
    await wait(STEP_DELAY_MS);
    return probe(true);
  }
}

module.exports = { STEP_DELAY_MS, pacedInputs, verifyOnceAgain };
