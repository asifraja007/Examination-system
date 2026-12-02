const timer = document.getElementById("timer");
const deadline = performance.now() + Number(timer.dataset.ms);
const submit = document.querySelector("main form button");

function updateTimer() {
    const seconds = Math.max(0, Math.ceil((deadline - performance.now()) / 1000));
    const minutes = Math.floor(seconds / 60);
    timer.textContent = seconds
        ? `Time remaining: ${minutes}:${String(seconds % 60).padStart(2, "0")}`
        : "Time expired";
    if (!seconds) {
        submit.disabled = true;
        clearInterval(interval);
    }
}

const interval = setInterval(updateTimer, 250);
updateTimer();
