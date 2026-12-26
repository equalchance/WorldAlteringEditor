/*******************************************************************************
/*                 O P E N  S O U R C E  --  V I N I F E R A                  **
/*******************************************************************************
 *  @brief  Settings for the Lua library: the same script must do the same on every PC.
 *          The compiler puts this file in front of every file of the library.
 *
 *  SPDX-License-Identifier: GPL-3.0-or-later
 *  Copyright (c) 2020-2026 Vinifera contributors
 ******************************************************************************/

#pragma once

/**
 *  Lua takes these from the clock and from addresses in memory.
 */
#define luai_makeseed(L) 0u
#define l_randomizePivot() 0u
#define STRCACHE_N 1        // texts from the game are remembered by their address
#define STRCACHE_M 2

/**
 *  pow() of the C library can give another last digit on another processor. Whole powers by multiplying give the same
 *  everywhere, and IEEE defines the square root. Here and not in the DLL, so that it is compiled with the exact
 *  floating point of the library.
 */
#ifdef __cplusplus
#include <math.h>
static inline double TI_Lua_Power(double base, double exponent)
{
    if (exponent == 0.5) return sqrt(base);
    if (exponent != floor(exponent) || exponent > 1024.0 || exponent < -1024.0) return 0.0 * HUGE_VAL;

    double result = 1.0;
    double square = base;
    for (int n = exponent < 0.0 ? -(int)exponent : (int)exponent; n > 0; n >>= 1) {
        if (n & 1) result *= square;
        square *= square;
    }
    return exponent < 0.0 ? 1.0 / result : result;
}
#define luai_numpow(L, a, b) ((void)L, TI_Lua_Power(a, b))
#endif
