#pragma once
#include <cmath>
#include "scssdk_value.h"

namespace truckradio {
// Same float-rounding points and Euler roll/pitch/heading order as Local Radio.
// Attribution and original MIT notice: THIRD_PARTY_NOTICES.md / upstream-LICENSE.txt.
inline scs_value_fvector_t add(scs_value_fvector_t a,scs_value_fvector_t b) {
    return {a.x+b.x,a.y+b.y,a.z+b.z};
}
inline scs_value_fvector_t rotate(scs_value_euler_t a,scs_value_fvector_t v) {
    constexpr double tau=6.283185307179586476925286766559;
    const double r=a.roll*tau,p=a.pitch*tau,h=a.heading*tau;
    const double x=v.x*std::cos(r)-v.y*std::sin(r);
    const double y=v.x*std::sin(r)+v.y*std::cos(r);
    const double py=y*std::cos(p)-v.z*std::sin(p);
    const double pz=y*std::sin(p)+v.z*std::cos(p);
    return {static_cast<float>(x*std::cos(h)+pz*std::sin(h)),static_cast<float>(py),
            static_cast<float>(-x*std::sin(h)+pz*std::cos(h))};
}
inline bool finite(scs_value_fvector_t v) { return std::isfinite(v.x)&&std::isfinite(v.y)&&std::isfinite(v.z); }
inline bool finite(scs_value_euler_t v) { return std::isfinite(v.heading)&&std::isfinite(v.pitch)&&std::isfinite(v.roll); }
inline bool finite(scs_value_fplacement_t v) { return finite(v.position)&&finite(v.orientation); }
inline bool finite(scs_value_dplacement_t v) {
    return std::isfinite(v.position.x)&&std::isfinite(v.position.y)&&std::isfinite(v.position.z)&&finite(v.orientation);
}
inline bool headPosition(scs_value_dplacement_t world,scs_value_fplacement_t cabin,
                         scs_value_fplacement_t head,scs_value_fvector_t cabinConfig,
                         scs_value_fvector_t headConfig,double& x,double& z) {
    auto local=add(add(cabinConfig,cabin.position),rotate(cabin.orientation,add(headConfig,head.position)));
    auto offset=rotate(world.orientation,local);
    x=world.position.x+offset.x; z=world.position.z+offset.z;
    return finite(local)&&finite(offset)&&std::isfinite(x)&&std::isfinite(z)&&std::isfinite(x*x+z*z);
}
}
