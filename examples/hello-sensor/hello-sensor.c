/*
 * hello-sensor: a tiny QNX 8.0 program used by the IFS Doctor walkthrough.
 * It fakes a temperature sensor and logs readings once a second.
 * It links against libm (sqrt/sin), so the image needs libm as well as libc.
 *
 * Build with the QNX SDP 8.0 toolchain:
 *   qcc -Vgcc_ntox86_64 -o hello-sensor hello-sensor.c -lm
 */
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>
#include <unistd.h>

int main(int argc, char *argv[])
{
    int count = (argc > 1) ? atoi(argv[1]) : 5;
    double sum = 0.0, sumsq = 0.0;

    for (int i = 1; i <= count; i++) {
        double t = 21.0 + 2.5 * sin(i * 0.7) + (rand() % 100) / 200.0;
        sum += t;
        sumsq += t * t;
        double mean = sum / i;
        double sd = sqrt(sumsq / i - mean * mean);
        printf("hello-sensor: reading %d = %.2f C (mean %.2f, sd %.2f)\n", i, t, mean, sd);
        fflush(stdout);
        sleep(1);
    }
    return 0;
}
