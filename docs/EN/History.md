# MAGNOS History

**MAGNOS**, originally known as **M12**, is an independent research operating system whose development began in 2012 in the city of Mashhad, Iran.

### The Beginning; 2012–2015

The initial version of M12 was a 32-bit operating system based on x86 processors. It was designed using a monolithic architecture and developed in the C programming language.

This version included infrastructure for running C# applications in userland. It consisted of a Garbage Collector and an AOT tool that translated CIL intermediate language into assembly. A significant portion of the system applications was also written in C#.

The first release of this operating system was completed in 2015.

### Transition to 64-bit; 2019

In 2019, the project was rewritten to support 64-bit processors in the x86-64 family. The monolithic architecture was retained at this stage, with the primary focus on development and compatibility with the 64-bit environment.

### Moving Toward a Microkernel Architecture; 2021

Subsequently, with the goal of making greater use of C# and creating a more independent and extensible structure, the operating system's architecture was changed from monolithic to microkernel.

In this architecture, many system components, including drivers, were moved out of the kernel and into userland. These components were gradually rewritten in C# as well.

This phase of the architectural transformation was completed in 2021.

### Development of a New Generation of AOT; Since 2024

In 2024, a major rewrite of the AOT tool began. The goal was to create a more complete and capable compiler that could translate a broader range of C# language features and CIL code into assembly.

Development of this infrastructure is still ongoing. Support for other processor architectures, including ARM64, is also part of MAGNOS's development plans.

### The Birth of MAGNOS; 2026

In 2026, the operating system was once again substantially rewritten, and its new generation was released under the name **MAGNOS** (**Microkernel Architecture for General-purpose, Networked, and Optimized Systems**). In this version, C# plays a central role in the development of the kernel and operating system components.

One of the key capabilities of this generation is support for **LAL (Linux Abstraction Layer)**. By providing compatibility mechanisms for Linux system interfaces, this layer makes it possible to run software developed for the Linux environment on MAGNOS. One of the goals of this capability is to provide a foundation for running GNU tools and the GNU environment.

### Philosophy and Vision

MAGNOS is an independent project built on its own design and development efforts. Although many of its fundamental concepts are shared with other operating systems, its architecture and development path have been shaped by independent goals and engineering decisions.

The goal of MAGNOS is to build an operating system that combines **high speed and performance with reliability, stability, and extensibility**, while making use of modern architectural concepts and hardware technologies.

Our vision is for MAGNOS to become a reliable choice in environments where stability, security, and dependability are essential.

MAGNOS is an independent, non-profit project, and its continued development requires time, effort, and the support of the community.

If you believe in the future of independent operating systems, join us in developing MAGNOS by contributing, providing feedback, reporting issues, or offering financial support.

**MAGNOS: Independent by design, committed to stability, and built for dependable performance.**
