# Shipping: from idea to live, fast and safe

Goal: less time from commit to live, with no more reverts than before. The same rules as in the
[setup prompt](https://gist.github.com/ma3u/09e76d3b604d132673bc4a59b092709a), with this repository's commands.

## While you work

1. Start from a definition of done: an issue, a spec or a failing test. If there is none, write one first.
2. Run the tests for what you changed, once. `scripts/check.sh` picks them. Run `scripts/test-mac.sh` once before
   you push a change to `swift/` or `apps/ios/`. Don't re-run passing tests.
3. If the check for one area takes more than two minutes, use a smaller part of it, or propose one.
4. Split slow commands into independent parts and run them at the same time, without overloading the machine.
5. Prove a change that people see in the simulator or a local build first. TestFlight and the stores come last.
6. One pull request, one purpose. List other problems you find, don't fix them on the side.
7. Put the evidence in the pull request: the command, its result, a screenshot, and what you did not check.

## When you change the pipeline

1. Measure first: median and slowest 5 percent from push to green, waiting time for a runner, and the job that finishes last.
2. Say what you optimise: waiting time or machine minutes. They need different changes.
3. Work in this order, one change per pull request, with the times before and after:
   1. Skip what the change can't break: path filters, tests chosen by changed files. macOS runners start only on `main`, by hand and weekly.
   2. Stop early: cheap checks first, cancel older runs of the same pull request. Never cancel a running deploy.
   3. Remove double work: the same commit tested by `push` and `pull_request`, coverage that repeats the tests.
   4. Split the slowest suite by measured time, not by file count.
   5. Cache, and keep the cache only if the run gets faster.
   6. Build once and deploy what was tested.
   7. Try faster runners last, and compare the price.
4. Keep a change only if the pipeline is faster and still finds the same faults.
5. Never get speed by removing a check, lowering a threshold, or hiding a failure with a retry or `continue-on-error`.
6. A required check must always report. A workflow skipped by a path filter stays pending and blocks the merge, so skip inside the job.
   `main` has no required checks today: look at the checks yourself before you ask for the merge.

## Deploy

1. A merge that changes `docs/` publishes the website. The apps ship only from the release scripts, and finished
   changes share one build.
2. A person approves the merge and every upload to TestFlight, Google Play or the Microsoft Store. The agent that
   wrote the change never approves it.
3. Know the way back before you deploy. Afterwards open what was published and do one real
   thing in it, such as importing a sample report.
4. Red main means stop: repair or revert first, then continue.
5. Every incident leaves a test that would have caught it.

## Every week

Compare three numbers: time to first feedback, machine minutes, and reverted pull requests as a share of merged ones.
