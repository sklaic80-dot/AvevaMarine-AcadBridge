using Aveva.PDMS.PMLNet;

[assembly: PMLNetCallable()]

    [PMLNetCallable()]
    public class Hello
    {
        [PMLNetCallable()]
        public Hello() { }

        [PMLNetCallable()]
        public void Assign(Hello that) { }

        [PMLNetCallable()]
        public string Say() { return "hello from .NET"; }
    }
